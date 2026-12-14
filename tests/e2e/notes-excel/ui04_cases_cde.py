"""UI-04 phase B, cases C (notes CRUD through the real UI), D (authorization parity) and E (timestamps)."""
import json
import re

from playwright.sync_api import TimeoutError as PlaywrightTimeout

import common
import db
import ui
from ui04_kit import API, ASIDE, CLOSED_JS, FOCUS_JS, PERSONAS, Section, a, check, err1, sha
from probe_kit import set_culture


class PostWatch:
    """Records every POST to the annotation endpoints a page sends (route, status once answered)."""

    def __init__(self, page):
        self.page, self.items = page, []
        page.on("request", self._req)
        page.on("response", self._resp)

    def _req(self, r):
        if r.method == "POST" and "/Api/Calendar/Annotations/" in r.url:
            self.items.append({"route": r.url.split("/Annotations/")[1].split("?")[0], "req": r, "status": None, "body": r.post_data})

    def _resp(self, r):
        for it in self.items:
            if it["req"] is r.request:
                it["status"] = r.status

    def routes(self, name=None):
        return [i for i in self.items if name is None or i["route"] == name]

    def stop(self):
        for ev, fn in (("request", self._req), ("response", self._resp)):
            try:
                self.page.remove_listener(ev, fn)
            except Exception:  # noqa: BLE001 - the page may already be closed
                pass


def li_sel(nid):
    return f'{ASIDE} li.cal-note[data-note-id="{nid}"]'


def btn_sel(nid, act):
    return f'{li_sel(nid)} [data-act="{act}:{nid}"]'


NOTE_LIVE_JS = """(id) => { const li = document.querySelector('#calCellNotesAside li.cal-note[data-note-id="' + id + '"]'); return !!li && !li.classList.contains('cal-note--deleted') && !!li.querySelector('.cal-note__text'); }"""
NOTE_DELETED_JS = """(id) => { const li = document.querySelector('#calCellNotesAside li.cal-note[data-note-id="' + id + '"]'); return !!li && li.classList.contains('cal-note--deleted'); }"""
NOTE_GONE_JS = """(id) => !document.querySelector('#calCellNotesAside li.cal-note[data-note-id="' + id + '"]')"""
NOTE_TEXT_JS = """([id, text]) => { const li = document.querySelector('#calCellNotesAside li.cal-note[data-note-id="' + id + '"]'); const t = li && li.querySelector('.cal-note__text'); return !!t && t.textContent === text; }"""
MARKER_TEXT_JS = """(sel) => { const m = document.querySelector(sel); return m ? m.textContent.trim() : null; }"""
MARKER_IS_JS = """([sel, want]) => { const m = document.querySelector(sel); const t = m ? m.textContent.trim() : null; return t === want; }"""


def norm_body(text):
    """A response body with the ids that legitimately echo the request taken out (a refusal must not differ by anything else)."""
    t = text or ""
    t = re.sub(r'"target"\s*:\s*\d+', '"target":T', t)
    t = re.sub(r'(?i)data-target="[^"]*"', 'data-target=""', t)
    t = re.sub(r'(?i)target=\d+', 'target=T', t)
    t = re.sub(r'"noteId"\s*:\s*\d+', '"noteId":N', t)
    t = re.sub(r'"rowId"\s*:\s*"(user|shift)-\d+"', r'"rowId":"\1-T"', t)                  # CellFragment indicators echo the requested target id (same as "target")
    t = re.sub(r'(?i)(__RequestVerificationToken"[^>]*?value=")[^"]*', r'\1T', t)
    t = re.sub(r'(?i)nonce="[^"]*"', 'nonce=""', t)
    t = re.sub(r"\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} UTC", "T UTC", t)                  # the error page prints the time of the request
    t = re.sub(r"\(\d+(?:\.\d+)?%[^)]*\)", "(P%)", t)                    # the host's "Disk space ... (4.6% free)" banner changes while the run writes
    return re.sub(r"\s+", " ", t)


def differences(ref, got):
    """Fields in which a refusal differs from the answer for an unknown id."""
    out = []
    for f in ("status", "ct", "cc", "pragma", "expires"):
        if (ref.get(f) or None) != (got.get(f) or None):
            out.append(f"{f}: {ref.get(f)!r} vs {got.get(f)!r}")
    x, y = norm_body(ref.get("text")), norm_body(got.get("text"))
    if x != y:
        n = next((k for k in range(min(len(x), len(y))) if x[k] != y[k]), min(len(x), len(y)))
        out.append(f"body differs at {n} of {len(x)}/{len(y)}: {a(x[max(0, n - 40):n + 70])} vs {a(y[max(0, n - 40):n + 70])}")
    return out


def row_of(nid):
    rows = db.q("SELECT * FROM CalendarCellNotes WHERE Id = ?", (nid,))
    return rows[0] if rows else None


class CasesCDE:
    # ----------------------------------------------------------------------------------------------------------------
    # shared UI helpers
    # ----------------------------------------------------------------------------------------------------------------
    def click_post(self, page, selector, route, expect_status=None, what="", allow=()):
        """A real click that must send POST ``route``; -> the response (its status is asserted when ``expect_status`` is given)."""
        sent = []

        def on_request(r):
            if r.method == "POST" and f"/Annotations/{route}" in r.url:
                sent.append(r)
        page.on("request", on_request)
        try:
            with self.allow(page, *allow):
                for attempt in (1, 2, 3):
                    before = len(sent)
                    try:
                        with page.expect_response(lambda r: r.request.method == "POST" and f"/Annotations/{route}" in r.url, timeout=7000 if attempt < 3 else 15000) as info:
                            page.click(selector)
                        resp = info.value
                        break
                    except PlaywrightTimeout:
                        if len(sent) > before:
                            raise                         # a request left and its answer is missing: that is not a swallowed press
                        state = page.evaluate("""(sel) => { const b = document.querySelector(sel); const t = document.getElementById('calNoteText'); const st = document.querySelector('#calCellNotesAside [role=status], #calNotesPageRoot [role=status]');
                            return { button: !!b, disabled: b ? b.disabled : null, ariaDisabled: b ? b.getAttribute('aria-disabled') : null, editorTextLength: t ? t.value.length : null, status: st ? st.textContent.trim().slice(0, 80) : null }; }""", selector)
                        self.note("press-swallowed", what=what or selector, attempt=attempt, state=state)
                        if attempt == 3:
                            raise AssertionError(f"{what or selector}: three presses sent no POST {route} (state {a(state)})")
        finally:
            page.remove_listener("request", on_request)
        if expect_status is not None and resp.status != expect_status:
            raise AssertionError(f"{what or selector}: POST {route} answered {resp.status} (expected {expect_status}): {a(resp.text()[:160])}")
        return resp

    def confirm_dialog(self, page, ok=True):
        """The FeedbackModal question: -> its text; answers it."""
        page.wait_for_selector(".modal--feedback.is-open", timeout=8000)
        text = page.evaluate("() => document.querySelector('.modal--feedback.is-open').innerText")
        page.click(f'.modal--feedback.is-open [data-action="{"ok" if ok else "cancel"}"]')
        ui.wait_fn(page, "() => !document.querySelector('.modal--feedback.is-open')", timeout=8000)
        return text

    def marker_state(self, page, kind, date, row=None):
        return page.evaluate(MARKER_TEXT_JS, self.marker_sel(kind, date, row))

    def wait_marker(self, page, kind, date, want, row=None, timeout=15000):
        ui.wait_fn(page, MARKER_IS_JS, arg=[self.marker_sel(kind, date, row), want], timeout=timeout)

    def open_cell(self, page, kind, date, row=None):
        """The panel on a cell by its marker (a cell with notes) - else by the key."""
        if self.marker_state(page, kind, date, row) is not None:
            return self.open_by_marker(page, kind, date, row)
        if kind == "header":
            raise AssertionError(f"the date header {date} has no marker (no notes yet)")
        return self.open_by_key(page, row, date)

    def start_edit(self, page, nid):
        page.click(btn_sel(nid, "edit"))
        page.wait_for_selector(f"{li_sel(nid)} .cal-note-editor textarea#calNoteText", timeout=8000)

    def second_session(self, persona=None, key="s2"):
        """Another browser session of the persona (the 'someone else changed it' actor), parked on the Shifts page."""
        return self.actor(persona or PERSONAS["writer"], key)

    # ----------------------------------------------------------------------------------------------------------------
    # C - notes through the real UI
    # ----------------------------------------------------------------------------------------------------------------
    def case_c(self):
        P = self.problems["C"]
        i, d, sc = self.ids, self.d, self.scope
        w, e = PERSONAS["writer"], PERSONAS["author2"]
        row = f"user-{i.subject}"
        page = self.page(w)
        ui.goto(page, self.shifts_url())
        self.require_feature(page)
        ui.wait_realtime(page)
        self.c_state = {}
        self.c_add(page, P, row)
        self.c_empty(page, P, row)
        self.c_edit(page, P, row)
        self.c_conflict(page, P, row)
        self.c_delete_restore(page, P, row)
        self.c_moderation(page, P)
        self.c_history(page, P, row)
        self.c_double_submit(page, P, row)
        self.c_limit(page, P, row)
        self.c_hostile(page, P, row)

    def c_add(self, page, P, row):
        i, d, sc = self.ids, self.d, self.scope
        w = PERSONAS["writer"]
        with Section(P, "C1/add-through-the-ui"):
            origin = ui.doc_origin(page)          # the document identity: opening the panel changes the URL by the history API, which is not a reload
            posts = PostWatch(page)
            try:
                s = self.open_by_key(page, row, d["d3"])
                check(P, s["editor"] is not None and s["editor"]["mode"] == "new", f"C1: Shift+F2 on an empty cell opens no new-note editor: {s['editor']}")
                check(P, s["editor"] is not None and s["editor"]["focused"], "C1: the new-note editor does not hold the keyboard focus")
                self.c_state["c1_text"] = self.tag("C1 first note")
                page.fill("#calNoteText", self.c_state["c1_text"])
                resp = self.click_post(page, ASIDE + " [data-act=save]", "Note", 201, "C1 save")
                body = resp.json()
                nid = (body.get("note") or {}).get("id")
                self.c_state["note1"] = nid
                self.notes["C1"] = nid
                if nid:
                    self.note_ids.append(nid)
                page.wait_for_selector(li_sel(nid), timeout=8000)
                s = self.panel(page)
                n = self.note_by_id(s, nid)
                check(P, n is not None and n["text"] == self.c_state["c1_text"] and n["mine"], f"C1: the saved note is not listed with its text as mine: {a(n)}")
                check(P, s["editor"] is None, "C1: the editor stays open after a successful save")
                check(P, (s["status"] or "").strip() == self.en["CellNotes_Saved"], f"C1: the status text is {a(s['status'])}, expected {a(self.en['CellNotes_Saved'])}")
                self.wait_marker(page, "person", d["d3"], "1", row)
                check(P, ui.doc_origin(page) == origin, "C1: the page loaded a new document while the note was added")
                check(P, len(posts.routes("Note")) == 1, f"C1: {len(posts.routes('Note'))} POSTs to Note for one save")
                dbrow = row_of(nid)
                want = {"Text": self.c_state["c1_text"], "AuthorUserId": self.uid[w], "Version": 1, "ScopeKey": sc, "AnchorKind": 2, "TargetId": i.subject, "Date": d["d3"]}
                got = {k: (dbrow[k] if dbrow else None) for k in want}
                check(P, got == want, f"C1: the stored row is {a(got)}, expected {a(want)}")
                # a second note through the add button: the marker count follows
                self.press_add(page)
                text2 = self.tag("C1 second note")
                page.fill("#calNoteText", text2)
                resp = self.click_post(page, ASIDE + " [data-act=save]", "Note", 201, "C1 second save")
                nid2 = (resp.json().get("note") or {}).get("id")
                self.c_state["note2"] = nid2
                if nid2:
                    self.note_ids.append(nid2)
                self.wait_marker(page, "person", d["d3"], "2", row)
                check(P, ui.doc_origin(page) == origin, "C1: the page loaded a new document while the second note was added")
            finally:
                posts.stop()

    def c_empty(self, page, P, row):
        d = self.d
        with Section(P, "C2/empty-note-is-refused-in-the-ui"):
            posts = PostWatch(page)
            try:
                if not self.panel(page)["asideVisible"]:
                    self.open_by_key(page, row, d["d3"])
                for attempt in (1, 2):
                    if not page.evaluate("() => !!document.getElementById('calNoteText')"):
                        self.press_add(page)
                    page.fill("#calNoteText", "   \n  ")
                    page.click(ASIDE + " [data-act=save]")
                    try:
                        ui.wait_fn(page, "() => !!document.querySelector('#calCellNotesAside .cal-note-editor__error')", timeout=5000)
                        break
                    except Exception:
                        if attempt == 2:
                            raise
                        self.note("press-swallowed", what="empty-save", attempt=attempt)
                s = self.panel(page)
                check(P, s["editor"] is not None and s["editor"]["error"] == self.en["CellNotes_ErrEmpty"], f"C2: the error is {a(s['editor'] and s['editor']['error'])}, expected {a(self.en['CellNotes_ErrEmpty'])}")
                check(P, len(posts.routes()) == 0, f"C2: an empty note was posted ({[p['route'] for p in posts.routes()]})")
                check(P, page.evaluate("() => document.getElementById('calNoteText').getAttribute('aria-invalid')") == "true", "C2: the textarea is not marked aria-invalid")
                page.click(ASIDE + " [data-act=cancel]")
                if page.evaluate("() => !!document.querySelector('.modal--feedback.is-open')"):
                    self.confirm_dialog(page, ok=True)
                ui.wait_fn(page, "() => !document.getElementById('calNoteText')", timeout=5000)
            finally:
                posts.stop()

    def c_edit(self, page, P, row):
        d = self.d
        with Section(P, "C3/edit-with-version-check"):
            nid = self.c_state["note1"]
            posts = PostWatch(page)
            try:
                self.start_edit(page, nid)
                s = self.panel(page)
                check(P, s["editor"]["mode"] == "edit" and s["editor"]["value"] == self.c_state["c1_text"], f"C3: the editor holds {a(s['editor']['value'])}")
                new = self.tag("C3 edited text")
                page.fill("#calNoteText", new)
                resp = self.click_post(page, ASIDE + " [data-act=save]", "NoteEdit", 200, "C3 save")
                sent = json.loads(posts.routes("NoteEdit")[0]["body"] or "{}")
                check(P, sent.get("baseVersion") == 1 and sent.get("noteId") == nid, f"C3: the edit carries {sent} (expected baseVersion 1)")
                ui.wait_fn(page, NOTE_TEXT_JS, arg=[nid, new], timeout=8000)
                n = self.note_by_id(self.panel(page), nid)
                check(P, n["edited"] and self.en["CellNotes_Edited"] in n["edited"], f"C3: no 'edited' mark after an edit: {a(n['edited'])}")
                dbrow = row_of(nid)
                check(P, dbrow["Version"] == 2 and dbrow["Text"] == new, f"C3: the row is version {dbrow['Version']} / {a(dbrow['Text'])}")
                self.c_state["c3_text"] = new
                revs = db.q("SELECT Version, ChangeKind FROM CalendarCellNoteRevisions WHERE CellNoteId = ? ORDER BY Version", (nid,))
                check(P, [r["Version"] for r in revs] == [1, 2], f"C3: the revisions are {[dict(r) for r in revs]}")
            finally:
                posts.stop()

    def make_conflict(self, page, P, nid, typed, theirs, tag):
        """Edit ``nid`` in ``page`` (dirty), let a second session of the same author change it, press Save -> the conflict UI.  -> the panel state."""
        two = self.second_session()
        cur = db.scalar("SELECT Version FROM CalendarCellNotes WHERE Id = ?", (nid,))
        self.start_edit(page, nid)
        page.fill("#calNoteText", typed)
        res = self.post(PERSONAS["writer"], "NoteEdit", {"noteId": nid, "text": theirs, "baseVersion": cur}, key="s2")
        check(P, res["status"] == 200, f"{tag}: the second session's edit answered {res['status']} {a(res['text'][:120])}")
        ui.wait_fn(page, "() => !!document.querySelector('#calCellNotesAside .cal-note-editor__changed')", timeout=15000)
        s = self.panel(page)
        check(P, s["editor"] is not None and s["editor"]["value"] == typed, f"{tag}: the typed text was replaced after the other session saved: {a(s['editor'] and s['editor']['value'])}")
        check(P, s["editor"] is not None and s["editor"]["changed"] == self.en["CellNotes_ChangedElsewhere"], f"{tag}: the 'changed elsewhere' notice is {a(s['editor'] and s['editor']['changed'])}")
        with self.allow(page, 409):
            with page.expect_response(lambda r: r.request.method == "POST" and "/Annotations/NoteEdit" in r.url) as info:
                page.click(ASIDE + " [data-act=save]")
        check(P, info.value.status == 409, f"{tag}: Save on a stale version answered {info.value.status} (expected 409)")
        ui.wait_fn(page, "() => !!document.querySelector('#calCellNotesAside .cal-note-conflict')", timeout=8000)
        s = self.panel(page)
        ed = s["editor"]
        check(P, ed is not None and ed["conflict"] and ed["saveDisabled"], f"{tag}: the conflict UI is not shown / Save is not disabled: {a(ed)}")
        check(P, ed is not None and ed["value"] == typed, f"{tag}: the typed text was lost by the conflict: {a(ed and ed['value'])}")
        check(P, ed is not None and ed["conflictTheirs"] == theirs, f"{tag}: the other version shown is {a(ed and ed['conflictTheirs'])}")
        check(P, page.evaluate("() => { const c = document.querySelector('#calCellNotesAside .cal-note-conflict'); return c && c.getAttribute('role'); }") == "alert", f"{tag}: the conflict block is not role=alert")
        labels = page.evaluate("() => Array.from(document.querySelectorAll('#calCellNotesAside .cal-note-conflict__actions button')).map(b => b.getAttribute('data-act') + '|' + b.textContent.trim())")
        check(P, sorted(labels) == sorted([f"conflict:overwrite|{self.en['CellNotes_Overwrite']}", f"conflict:useTheirs|{self.en['CellNotes_UseTheirs']}", f"conflict:keepEditing|{self.en['CellNotes_KeepEditing']}"]),
              f"{tag}: the conflict buttons are {a(labels)}")
        return s

    def c_conflict(self, page, P, row):
        d = self.d
        w = PERSONAS["writer"]
        nid = self.c_state["note1"]
        with Section(P, "C4/edit-conflict"):
            # round 1: Overwrite
            mine = self.tag("C4 mine overwrite")
            theirs = self.tag("C4 theirs one")
            self.make_conflict(page, P, nid, mine, theirs, "C4a")
            self.click_post(page, ASIDE + ' [data-act="conflict:overwrite"]', "NoteEdit", 200, "C4 overwrite")
            ui.wait_fn(page, NOTE_TEXT_JS, arg=[nid, mine], timeout=8000)
            row_now = row_of(nid)
            check(P, row_now["Text"] == mine and row_now["Version"] >= 4, f"C4: Overwrite left {a(row_now['Text'])} v{row_now['Version']}")
            # round 2: Use theirs
            mine2 = self.tag("C4 mine useTheirs")
            theirs2 = self.tag("C4 theirs two")
            self.make_conflict(page, P, nid, mine2, theirs2, "C4b")
            posts = PostWatch(page)
            try:
                page.click(ASIDE + ' [data-act="conflict:useTheirs"]')
                ui.wait_fn(page, "(t) => { const e = document.getElementById('calNoteText'); return !!e && e.value === t && !document.querySelector('#calCellNotesAside .cal-note-conflict'); }", arg=theirs2, timeout=8000)
                s = self.panel(page)
                check(P, s["editor"] is not None and s["editor"]["value"] == theirs2 and not s["editor"]["saveDisabled"] and not s["editor"]["conflict"],
                      f"C4: after 'use their version' the editor should hold their text with Save enabled: {a(s['editor'])}")
                self.settle_posts(posts)
                check(P, len(posts.items) == 0, f"C4: 'use theirs' posted {[p['route'] for p in posts.items]}")
                page.click(ASIDE + " [data-act=cancel]")
                if page.evaluate("() => !!document.querySelector('.modal--feedback.is-open')"):
                    self.confirm_dialog(page, ok=True)
                ui.wait_fn(page, "() => !document.getElementById('calNoteText')", timeout=5000)
            finally:
                posts.stop()
            check(P, row_of(nid)["Text"] == theirs2, "C4: 'use theirs' changed the stored text")
            # round 3: Keep editing
            mine3 = self.tag("C4 mine keepEditing")
            theirs3 = self.tag("C4 theirs three")
            self.make_conflict(page, P, nid, mine3, theirs3, "C4c")
            page.click(ASIDE + ' [data-act="conflict:keepEditing"]')
            ui.wait_fn(page, "() => !document.querySelector('#calCellNotesAside .cal-note-conflict')", timeout=5000)
            s = self.panel(page)
            check(P, s["editor"] is not None and s["editor"]["value"] == mine3, f"C4: 'keep editing' lost the typed text: {a(s['editor'] and s['editor']['value'])}")
            self.note("keep-editing-focus", active=s["active"], inside=s["activeInside"], textareaFocused=bool(s["editor"] and s["editor"]["focused"]))
            if not (s["editor"] and s["editor"]["focused"]):
                self.finding("F-C-KEEP-EDITING-FOCUS", "low", f"After 'Keep editing' on the conflict the typed text is kept but the focus is on {s['active']}, not in the textarea (the user must click or Tab back in).", where="C4")
            page.click(ASIDE + " [data-act=cancel]")
            page.wait_for_selector(".modal--feedback.is-open", timeout=5000)        # typed text: the cancel asks before it discards
            self.confirm_dialog(page, ok=True)
            ui.wait_fn(page, "() => !document.getElementById('calNoteText')", timeout=5000)
            check(P, row_of(nid)["Text"] == theirs3, "C4: a discarded editor changed the stored text")

    def c_delete_restore(self, page, P, row):
        d = self.d
        with Section(P, "C5/delete-and-undo-by-the-author"):
            nid = self.c_state["note2"]
            text = self.tag("C1 second note")
            posts = PostWatch(page)
            try:
                s = self.panel(page)
                check(P, s["asideVisible"] == 1, "C5: the panel is not open")
                n = self.note_by_id(s, nid)
                check(P, n is not None and n["actions"] == ["edit", "delete", "history"], f"C5: the author's live note offers {a(n and n['actions'])}")
                # cancel the question: nothing is posted
                page.click(btn_sel(nid, "delete"))
                q = self.confirm_dialog(page, ok=False)
                check(P, self.en["CellNotes_ConfirmDeleteTitle"] in q and self.en["CellNotes_ConfirmDeleteOwn"] in q, f"C5: the question reads {a(q)}")
                check(P, len(posts.routes("NoteDelete")) == 0, "C5: Cancel on the question still deleted")
                f = page.evaluate(FOCUS_JS)
                check(P, f and f["inAside"], f"C5: after the Cancel button of the delete question the keyboard focus is on {a(f and (f['tag'], f['cls']))}, not back in the panel")
                if not (f and f["inAside"]):
                    self.finding("F-H-FOCUS-AFTER-DELETE-QUESTION", "medium", "After the delete question is answered 'no' (Cancel button or Escape) the keyboard focus is on <body>: it is not returned to the Delete button, so a keyboard user loses the place in the panel "
                                 "(WCAG 2.4.3). The module's own comment on afterWrite() says it handles 'a dialog was answered no'; here it does not restore the focus.", where="C5/H1")
                # confirm
                page.click(btn_sel(nid, "delete"))
                with page.expect_response(lambda r: r.request.method == "POST" and "/Annotations/NoteDelete" in r.url) as info:
                    self.confirm_dialog(page, ok=True)
                check(P, info.value.status == 200, f"C5: delete answered {info.value.status}")
                ui.wait_fn(page, NOTE_DELETED_JS, arg=nid, timeout=8000)
                s = self.panel(page)
                n = self.note_by_id(s, nid)
                check(P, n["text"] is None and n["deletedLabel"] == self.en["CellNotes_DeletedNote"] and n["hiddenLabel"] == self.en["CellNotes_DeletedHidden"],
                      f"C5: the placeholder is {a((n['text'], n['deletedLabel'], n['hiddenLabel']))}")
                check(P, n["actions"] == ["restore", "history"], f"C5: a deleted note offers {n['actions']} to its author (expected restore + history)")
                body_text = page.evaluate("() => document.querySelector('#calCellNotesAside').innerText")
                check(P, text not in body_text, "C5: the deleted note's text is still in the panel")
                self.wait_marker(page, "person", d["d3"], "1", row)
                dbrow = row_of(nid)
                check(P, dbrow["DeletedAt"] is not None and dbrow["DeletedByUserId"] == self.uid[PERSONAS["writer"]] and dbrow["DeletionKind"] == 1, f"C5: the stored deletion is {a({k: dbrow[k] for k in ('DeletedAt', 'DeletedByUserId', 'DeletionKind')})}")
                # undo
                with page.expect_response(lambda r: r.request.method == "POST" and "/Annotations/NoteRestore" in r.url) as info:
                    page.click(btn_sel(nid, "restore"))
                check(P, info.value.status == 200, f"C5: restore answered {info.value.status}")
                ui.wait_fn(page, NOTE_TEXT_JS, arg=[nid, text], timeout=8000)
                self.wait_marker(page, "person", d["d3"], "2", row)
                dbrow = row_of(nid)
                check(P, dbrow["DeletedAt"] is None and dbrow["Text"] == text, f"C5: after the undo the row is {a({k: dbrow[k] for k in ('DeletedAt', 'Text', 'Version')})}")
                s = self.panel(page)
                check(P, (s["status"] or "").strip() == self.en["CellNotes_RestoredAnnounce"], f"C5: the status is {a(s['status'])}, expected {a(self.en['CellNotes_RestoredAnnounce'])}")
            finally:
                posts.stop()

    def c_moderation(self, page, P):
        d, sc = self.d, self.scope
        w, e = PERSONAS["writer"], PERSONAS["author2"]
        with Section(P, "C6/moderator-and-author-undo"):
            ids = {}
            ids["emp_a"] = self.new_note(e, sc, "header", d["d3"], 0, "C6 employee note A", "C6a")
            ids["emp_b"] = self.new_note(e, sc, "header", d["d3"], 0, "C6 employee note B", "C6b")
            pe = self.page(e, "ui")
            ui.goto(pe, self.shifts_url())
            self.require_feature(pe)
            ui.wait_realtime(pe)
            # session of the moderator opens the cell; session of the employee opens it too
            ui.goto(page, self.shifts_url())
            s_mod = self.open_by_marker(page, "header", d["d3"])
            s_emp = self.open_by_marker(pe, "header", d["d3"])
            na = self.note_by_id(s_mod, ids["emp_a"])
            check(P, na is not None and na["actions"] == ["delete", "history"], f"C6: the moderator sees another author's live note with {a(na and na['actions'])} (expected delete + history)")
            ea = self.note_by_id(s_emp, ids["emp_a"])
            check(P, ea is not None and ea["actions"] == ["edit", "delete", "history"], f"C6: the author sees his live note with {a(ea and ea['actions'])}")
            # the moderator deletes the employee's note A (moderator deletion)
            page.click(btn_sel(ids["emp_a"], "delete"))
            page.wait_for_selector(".modal--feedback.is-open", timeout=8000)
            q = page.evaluate("() => document.querySelector('.modal--feedback.is-open').innerText")
            check(P, self.en["CellNotes_ConfirmDeleteOther"] in q, f"C6: the moderator's question is {a(q)}")
            with page.expect_response(lambda r: r.request.method == "POST" and "/Annotations/NoteDelete" in r.url) as info:
                page.click('.modal--feedback.is-open [data-action="ok"]')
            check(P, info.value.status == 200, f"C6: the moderator delete answered {info.value.status}")
            dbrow = row_of(ids["emp_a"])
            check(P, dbrow["DeletedAt"] is not None and dbrow["DeletedByUserId"] == self.uid[w] and dbrow["DeletionKind"] != 1, f"C6: the stored deletion is {a({k: dbrow[k] for k in ('DeletedByUserId', 'DeletionKind')})} (expected a moderator deletion)")
            self.c_state["mod_kind"] = dbrow["DeletionKind"]
            # the employee's session follows (live update) and offers NO restore for a moderator deletion
            ui.wait_fn(pe, NOTE_DELETED_JS, arg=ids["emp_a"], timeout=20000)
            ea = self.note_by_id(self.panel(pe), ids["emp_a"])
            check(P, ea["actions"] == ["history"], f"C6: the author of a moderator-deleted note is offered {ea['actions']} (only a moderator may undo it: history only)")
            res = self.post(e, "NoteRestore", {"noteId": ids["emp_a"], "version": row_of(ids["emp_a"])["Version"], "baseVersion": row_of(ids["emp_a"])["Version"]}, deliberate=(403, 404))
            check(P, res["status"] in (403, 404), f"C6: the author's direct restore of a moderator-deleted note answered {res['status']}")
            check(P, row_of(ids["emp_a"])["DeletedAt"] is not None, "C6: the author undid a moderator deletion")
            self.note("delete-other-wording", text=q.strip().replace("\n", " ")[:260])
            if "restore it" in q and ea["actions"] == ["history"]:
                self.finding("F-C-DELETE-OTHER-WORDING", "low", "The moderator's delete question says that after deleting another author's note 'only its author and moderators can read its text or restore it', but the author "
                             "is offered no restore and the server refuses his restore (C20: only a moderator undoes a moderator deletion). Wording promises the author an undo he does not get "
                             "(resource CellNotes_ConfirmDeleteOther, EN and HE to be checked by the owner).", where="C6")
            # the moderator undoes it (his own panel shows the deletion once the delete answer has been applied: a condition, not a sleep)
            ui.wait_fn(page, NOTE_DELETED_JS, arg=ids["emp_a"], timeout=20000)
            ma = self.note_by_id(self.panel(page), ids["emp_a"])
            check(P, ma["actions"] == ["restore", "history"], f"C6: the moderator is offered {ma['actions']} on the note he deleted")
            with page.expect_response(lambda r: r.request.method == "POST" and "/Annotations/NoteRestore" in r.url) as info:
                page.click(btn_sel(ids["emp_a"], "restore"))
            check(P, info.value.status == 200, f"C6: the moderator's undo answered {info.value.status}")
            ui.wait_fn(pe, NOTE_LIVE_JS, arg=ids["emp_a"], timeout=20000)
            check(P, row_of(ids["emp_a"])["DeletedAt"] is None, "C6: the moderator's undo left the note deleted")
            # the employee deletes his own note B: the moderator is offered NO restore, the author is
            pe.click(btn_sel(ids["emp_b"], "delete"))
            pe.wait_for_selector(".modal--feedback.is-open", timeout=8000)
            with pe.expect_response(lambda r: r.request.method == "POST" and "/Annotations/NoteDelete" in r.url) as info:
                pe.click('.modal--feedback.is-open [data-action="ok"]')
            check(P, info.value.status == 200, f"C6: the employee's own delete answered {info.value.status}")
            ui.wait_fn(page, NOTE_DELETED_JS, arg=ids["emp_b"], timeout=20000)
            mb = self.note_by_id(self.panel(page), ids["emp_b"])
            check(P, mb["actions"] == ["history"], f"C6: the moderator is offered {mb['actions']} on a note its author deleted (history only)")
            res = self.post(w, "NoteRestore", {"noteId": ids["emp_b"], "version": row_of(ids["emp_b"])["Version"], "baseVersion": row_of(ids["emp_b"])["Version"]}, deliberate=(403, 404))
            check(P, res["status"] in (403, 404), f"C6: a moderator's direct restore of an author-deleted note answered {res['status']}")
            check(P, row_of(ids["emp_b"])["DeletedAt"] is not None, "C6: a moderator undid an author deletion")
            ui.wait_fn(pe, NOTE_DELETED_JS, arg=ids["emp_b"], timeout=20000)
            eb = self.note_by_id(self.panel(pe), ids["emp_b"])
            check(P, eb["actions"] == ["restore", "history"], f"C6: the author is offered {eb['actions']} on the note he deleted")
            with pe.expect_response(lambda r: r.request.method == "POST" and "/Annotations/NoteRestore" in r.url) as info:
                pe.click(btn_sel(ids["emp_b"], "restore"))
            check(P, info.value.status == 200, f"C6: the author's undo answered {info.value.status}")
            ui.wait_fn(page, NOTE_LIVE_JS, arg=ids["emp_b"], timeout=20000)
            self.close_panel(page)
            self.close_panel(pe)

    def c_history(self, page, P, row):
        d = self.d
        w = PERSONAS["writer"]
        with Section(P, "C7/history-view-and-restore-a-version"):
            nid = self.c_state["note1"]
            self.open_cell(page, "person", d["d3"], row)
            posts = PostWatch(page)
            try:
                page.click(btn_sel(nid, "history"))
                ui.wait_fn(page, "() => document.querySelectorAll('#calCellNotesAside li.cal-rev').length > 0", timeout=10000)
                s = self.panel(page)
                h = s["history"]
                kinds = [r["kind"] for r in h["rows"]]
                check(P, h["title"] == self.en["CellNotes_HistoryTitle"], f"C7: the history title is {a(h['title'])}")
                check(P, self.en["CellNotes_RevCreated"] in kinds and self.en["CellNotes_RevEdited"] in kinds, f"C7: the history rows are {a(kinds)}")
                check(P, all(r["editor"] and r["time"] and re.match(r".*Z$", r["time"] or "") for r in h["rows"]), f"C7: a history row lacks the editor / a UTC time: {a(h['rows'][:2])}")
                v1 = [r for r in h["rows"] if r["version"] == 1]
                check(P, len(v1) == 1 and v1[0]["text"] == self.c_state["c1_text"] and v1[0]["restore"], f"C7: version 1 shows {a(v1)}")
                with page.expect_response(lambda r: r.request.method == "POST" and "/Annotations/NoteRestore" in r.url) as info:
                    page.click(f'{ASIDE} [data-act="restoreRev:{nid}:1"]')
                check(P, info.value.status == 200, f"C7: restoring version 1 answered {info.value.status}")
                ui.wait_fn(page, NOTE_TEXT_JS, arg=[nid, self.c_state["c1_text"]], timeout=8000)
                check(P, row_of(nid)["Text"] == self.c_state["c1_text"], "C7: the stored text is not version 1's after the restore")
                # the history is still open and now holds a 'restored' row
                ui.wait_fn(page, "() => Array.from(document.querySelectorAll('#calCellNotesAside li.cal-rev--restored')).length > 0", timeout=8000)
                page.click(ASIDE + " [data-act=closeHistory]")
                ui.wait_fn(page, "() => !document.querySelector('#calCellNotesAside .cal-notes-history')", timeout=5000)
                f = page.evaluate(FOCUS_JS)
                check(P, f and f["inAside"] and f["tag"] == "BUTTON", f"C7: after closing the history the focus is {a(f)} (expected the History button)")
            finally:
                posts.stop()
            self.close_panel(page)

    def c_double_submit(self, page, P, row):
        d = self.d
        with Section(P, "C8/one-post-per-double-press"):
            self.open_cell(page, "person", d["d3"], row)
            for how in ("dblclick", "held-enter"):
                posts = PostWatch(page)
                try:
                    self.press_add(page)
                    page.fill("#calNoteText", self.tag(f"C8 {how}"))
                    if how == "dblclick":
                        page.dblclick(ASIDE + " [data-act=save]")
                    else:
                        page.focus(ASIDE + " [data-act=save]")
                        for _ in range(6):
                            page.keyboard.down("Enter")
                        page.keyboard.up("Enter")
                    ui.wait_fn(page, "() => !document.getElementById('calNoteText')", timeout=10000)
                    self.settle_posts(posts)
                    n = len(posts.routes("Note"))
                    check(P, n == 1, f"C8: {how} on Save sent {n} POSTs to Note (expected exactly 1)")
                    rows = db.q("SELECT Id FROM CalendarCellNotes WHERE Text = ?", (self.tag(f"C8 {how}"),))
                    check(P, len(rows) == 1, f"C8: {how} stored {len(rows)} notes")
                    for r in rows:
                        self.note_ids.append(r["Id"])
                finally:
                    posts.stop()
            self.close_panel(page)

    def settle_posts(self, posts, quiet_ms=600):
        """Wait (a condition) until no request is pending and the count has not changed for ``quiet_ms``."""
        last = [-1]

        def stable():
            pending = any(p["status"] is None for p in posts.items)
            n = len(posts.items)
            ok = (not pending) and n == last[0]
            last[0] = n
            return ok
        db.wait_for(stable, timeout=10.0, interval=quiet_ms / 1000.0, what="the page's POSTs to settle")

    def c_limit(self, page, P, row):
        d, sc = self.d, self.scope
        w = PERSONAS["writer"]
        with Section(P, "C9/limit-2000"):
            self.open_cell(page, "person", d["d3"], row)
            self.press_add(page)
            # typing: the field stops at 2000
            page.focus("#calNoteText")
            pre = self.tag("C9 ")
            page.keyboard.type(pre + "L" * (1990 - len(pre)))
            page.keyboard.type("0123456789ABCDEFGHIJ")
            s = self.panel(page)
            check(P, s["editor"]["maxlength"] == "2000", f"C9: maxlength is {s['editor']['maxlength']}")
            check(P, len(s["editor"]["value"]) == 2000, f"C9: typing 2010 characters left {len(s['editor']['value'])}")
            check(P, (s["editor"]["counter"] or "").replace(" ", "") == "2000/2000", f"C9: the counter reads {a(s['editor']['counter'])}")
            posts = PostWatch(page)
            try:
                page.click(ASIDE + " [data-act=save]")
                ui.wait_fn(page, "() => !document.getElementById('calNoteText')", timeout=10000)
                self.settle_posts(posts)
                check(P, [p["status"] for p in posts.routes("Note")] == [201], f"C9: saving 2000 characters answered {[p['status'] for p in posts.routes('Note')]}")
            finally:
                posts.stop()
            for r in db.q("SELECT Id, LENGTH(Text) AS n FROM CalendarCellNotes WHERE Id > ? AND Text LIKE ?", (self.max_note, self.tag("C9 ") + "%")):
                self.note_ids.append(r["Id"])
                check(P, r["n"] == 2000, f"C9: the stored length is {r['n']} (expected 2000)")
            # paste: what the UI does is recorded (a silent cut is a known deferred item)
            self.press_add(page)
            page.focus("#calNoteText")
            page.keyboard.insert_text(self.tag("C9 paste ") + "P" * 2100)
            s = self.panel(page)
            self.note("paste-over-limit", pasted=2100, kept=len(s["editor"]["value"]), counter=s["editor"]["counter"], error=s["editor"]["error"])
            if len(s["editor"]["value"]) < 2100:
                self.limit("C9: a paste over the limit is cut silently by the textarea (maxlength) with no message - known deferred item, recorded, not failed")
            # programmatic over-limit text (the field's maxlength removed): the UI refuses locally with the limit named, nothing is posted
            posts = PostWatch(page)
            try:
                page.evaluate("""() => { const t = document.getElementById('calNoteText'); t.removeAttribute('maxlength'); t.value = 'Q'.repeat(2001); t.dispatchEvent(new Event('input', { bubbles: true })); }""")
                page.click(ASIDE + " [data-act=save]")
                ui.wait_fn(page, "() => !!document.querySelector('#calCellNotesAside .cal-note-editor__error')", timeout=5000)
                s = self.panel(page)
                want = self.en["CellNotes_ErrTooLong"].replace("{0}", "2000")
                check(P, s["editor"]["error"] == want, f"C9: the over-limit message is {a(s['editor']['error'])}, expected {a(want)}")
                self.settle_posts(posts)
                check(P, len(posts.routes("Note")) == 0, f"C9: an over-limit note was posted ({[p['status'] for p in posts.routes('Note')]})")
            finally:
                posts.stop()
            page.click(ASIDE + " [data-act=cancel]")
            if page.evaluate("() => !!document.querySelector('.modal--feedback.is-open')"):
                self.confirm_dialog(page, ok=True)
            # the server refuses 2001 as well (400) and stores nothing
            before = db.count("CalendarCellNotes")
            res = self.post(w, "Note", {"scope": sc, "kind": "person", "date": d["d3"], "target": self.ids.subject, "text": "Z" * 2001}, deliberate=(400,))
            check(P, res["status"] == 400 and "ANNOTATION_TOO_LONG" in res["text"].upper(), f"C9: the server answered {res['status']} {a(res['text'][:120])} to 2001 characters (expected 400 ANNOTATION_TOO_LONG)")
            check(P, db.count("CalendarCellNotes") == before, "C9: a 2001-character note was stored")
            self.close_panel(page)

    HOSTILE = ('<img src=x onerror="window.__ui04xss=1"> </script><script>window.__ui04xss=2</script> &lt;b&gt;bold&lt;/b&gt;\n'
               'RTL ‮evil‬ ⁦iso⁩ mixed שלום world ' + ("W" * 260) + "\nlast line")

    def c_hostile(self, page, P, row):
        d = self.d
        with Section(P, "C10/hostile-text-is-text"):
            self.open_cell(page, "person", d["d3"], row)
            self.press_add(page)
            text = self.tag("C10 ") + self.HOSTILE
            page.evaluate("(t) => { const e = document.getElementById('calNoteText'); e.value = t; e.dispatchEvent(new Event('input', { bubbles: true })); }", text)
            resp = self.click_post(page, ASIDE + " [data-act=save]", "Note", 201, "C10 save")
            nid = (resp.json().get("note") or {}).get("id")
            self.note_ids.append(nid)
            page.wait_for_selector(li_sel(nid), timeout=8000)
            s = self.panel(page)
            n = self.note_by_id(s, nid)
            stored = row_of(nid)["Text"]
            check(P, n["text"] == stored, f"C10: the shown text differs from the stored text ({len(n['text'] or '')} vs {len(stored)})")
            check(P, n["textChildren"] == 0, f"C10: the note text holds {n['textChildren']} child elements (markup was interpreted)")
            check(P, "<img" in (n["text"] or "") and "</script>" in (n["text"] or ""), "C10: the markup characters were stripped instead of shown as text")
            check(P, n["textDir"] == "auto", f"C10: the note text has dir={n['textDir']} (expected auto for mixed-direction text)")
            check(P, page.evaluate("() => window.__ui04xss") is None, "C10: the hostile text ran script")
            check(P, page.evaluate("() => document.querySelectorAll('#calCellNotesAside img, #calCellNotesAside script').length") == 0, "C10: an element from the note text exists in the panel")
            geo = page.evaluate("""(id) => { const li = document.querySelector('#calCellNotesAside li.cal-note[data-note-id="' + id + '"]'); const p = li.querySelector('.cal-note__text'); const a = document.getElementById('calCellNotesAside');
              return { textSW: p.scrollWidth, textCW: p.clientWidth, asideSW: a.scrollWidth, asideCW: a.clientWidth, docSW: document.documentElement.scrollWidth, docCW: document.documentElement.clientWidth,
                       white: getComputedStyle(p).whiteSpace, wrap: getComputedStyle(p).overflowWrap, brk: getComputedStyle(p).wordBreak }; }""", nid)
            check(P, geo["textSW"] <= geo["textCW"] + 1 and geo["asideSW"] <= geo["asideCW"] + 1, f"C10: the long token overflows the panel: {geo}")
            check(P, geo["docSW"] <= geo["docCW"] + 1, f"C10: the long token made the page scroll sideways: {geo}")
            bidi = [c for c in ("‮", "⁦") if c in (n["text"] or "")]
            self.note("bidi-controls-kept", kept=[hex(ord(c)) for c in bidi], storedLen=len(stored), typedLen=len(text))
            self.ev.setdefault("c", {})["hostileGeometry"] = geo
            self.close_panel(page)

    # ----------------------------------------------------------------------------------------------------------------
    # D - authorization parity
    # ----------------------------------------------------------------------------------------------------------------
    def make_d_fixtures(self):
        sc, d = self.scope, self.d
        w, e = PERSONAS["writer"], PERSONAS["author2"]
        n = self.notes
        n["Do1"] = self.new_note(w, sc, "header", d["d4"], 0, "D oren live", "Do1")
        n["Do2"] = self.new_note(w, sc, "header", d["d4"], 0, "D oren deleted by oren", "Do2")
        n["De1"] = self.new_note(e, sc, "header", d["d4"], 0, "D employee live", "De1")
        n["De2"] = self.new_note(e, sc, "header", d["d4"], 0, "D employee deleted by the moderator", "De2")
        n["De3"] = self.new_note(e, sc, "header", d["d4"], 0, "D employee deleted by himself", "De3")
        for persona, name in ((w, "Do2"), (e, "De3"), (w, "De2")):
            res = self.api_delete(persona, n[name])
            if res["status"] != 200:
                raise AssertionError(f"fixture delete of {name} as {persona} answered {res['status']}")

    def expected_actions(self, persona, name):
        """The rules (CalendarAnnotationPermissions): edit = author of a live note; delete = author or moderator of a live note; restore of a deleted note =
        its author (author deletion) or a moderator (moderator deletion); history = every reader."""
        w, e = PERSONAS["writer"], PERSONAS["author2"]
        author = {"Do1": w, "Do2": w, "De1": e, "De2": e, "De3": e}[name]
        deleted_by = {"Do2": "author", "De2": "moderator", "De3": "author"}.get(name)
        moderator = persona == w
        acts = []
        if deleted_by is None:
            if persona == author:
                acts.append("edit")
            if persona == author or moderator:
                acts.append("delete")
        else:
            if (deleted_by == "author" and persona == author) or (deleted_by == "moderator" and moderator):
                acts.append("restore")
        acts.append("history")
        return acts

    def case_d(self):
        P = self.problems["D"]
        i, d, sc = self.ids, self.d, self.scope
        w, e, third = PERSONAS["writer"], PERSONAS["author2"], PERSONAS["third"]
        with Section(P, "D0/personas-and-fixtures"):
            facts = {}
            for key in ("writer", "author2", "third", "teamonly", "other", "other_mod"):
                persona = PERSONAS[key]
                r_ = db.q("SELECT u.CompanyId AS desk, c.MoleculeId AS mol, u.IsActive AS active FROM Users u JOIN Companies c ON c.Id = u.CompanyId WHERE u.Id = ?", (self.uid[persona],))
                facts[persona] = dict(r_[0]) if r_ else None
            self.ev.setdefault("d", {})["personas"] = facts
            home = (i.desk, i.mol)
            for key in ("writer", "author2", "third"):
                f = facts[PERSONAS[key]]
                check(P, f and (f["desk"], f["mol"]) == home and f["active"] == 1, f"D0: persona '{key}' ({PERSONAS[key]}) is {f}, expected desk {i.desk} of molecule {i.mol}")
            f = facts[PERSONAS["teamonly"]]
            check(P, f and f["desk"] != i.desk and f["mol"] == i.mol, f"D0: the Team-only viewer is {f}, expected ANOTHER DESK of molecule {i.mol}")
            for key in ("other", "other_mod"):
                f = facts[PERSONAS[key]]
                check(P, f and f["desk"] != i.desk and f["mol"] != i.mol, f"D0: persona '{key}' ({PERSONAS[key]}) is {f}, expected another desk AND another molecule than {home}")
            self.make_d_fixtures()
        self.d_offered(P)
        self.d_actions_succeed(P)
        self.d_forbidden_visible(P)
        self.d_no_access(P)
        self.d_team_gate(P)

    def d_offered(self, P):
        d, sc = self.d, self.scope
        w, e, third = PERSONAS["writer"], PERSONAS["author2"], PERSONAS["third"]
        names = ["Do1", "Do2", "De1", "De2", "De3"]
        for persona in (w, e, third):
            with Section(P, f"D1/offered-actions-{persona}"):
                page = self.page(persona, "d")
                ui.goto(page, self.shifts_url())
                self.require_feature(page)
                s = self.open_by_marker(page, "header", d["d4"])
                cell = self.get(persona, API + "Cell?" + self.anchor_q(sc, "header", d["d4"], 0), key="d")
                check(P, cell["status"] == 200, f"D1 {persona}: GET Cell answered {cell['status']}")
                flags = {n["id"]: n for n in (cell["json"] or {}).get("notes", [])}
                for name in names:
                    nid = self.notes[name]
                    n = self.note_by_id(s, nid)
                    check(P, n is not None, f"D1 {persona}: the note {name} is not listed")
                    if n is None:
                        continue
                    want = self.expected_actions(persona, name)
                    check(P, n["actions"] == want, f"D1 {persona}: {name} offers {n['actions']}, the rules give {want}")
                    f = flags.get(nid, {})
                    from_flags = [x for x, ok in (("edit", f.get("canEdit")), ("delete", f.get("canDelete")), ("restore", f.get("canRestore"))) if ok]
                    if f.get("deleted"):
                        from_flags = [x for x in from_flags if x == "restore"]
                    else:
                        from_flags = [x for x in from_flags if x in ("edit", "delete")]
                    check(P, [x for x in n["actions"] if x != "history"] == from_flags, f"D1 {persona}: {name} offers {n['actions']} but GET Cell flags say {from_flags}")
                    if n["deleted"]:
                        check(P, n["text"] is None and n["deletedLabel"] == self.en["CellNotes_DeletedNote"] and n["hiddenLabel"] == self.en["CellNotes_DeletedHidden"], f"D1 {persona}: the deleted note {name} shows {a((n['text'], n['deletedLabel']))}")
                        flag_text = f.get("text")
                        check(P, flag_text in (None, ""), f"D1 {persona}: GET Cell sends the text of the deleted note {name} ({a(flag_text)})")
                inner = page.evaluate("() => document.querySelector('#calCellNotesAside').innerText")
                for leak in ("D oren deleted by oren", "D employee deleted by the moderator", "D employee deleted by himself"):
                    check(P, leak not in inner, f"D1 {persona}: the text of a deleted note ('{leak}') is visible in the list of the panel")
                check(P, s["add"], f"D1 {persona}: the panel offers no add-note button on a writable cell")
                # history of a deleted note: the author and moderators read the text, everybody else gets 'Text hidden'
                for name, who_reads in (("De3", {e, w}), ("De2", {e, w}), ("Do2", {w, e})):
                    nid = self.notes[name]
                    page.click(btn_sel(nid, "history"))
                    ui.wait_fn(page, "() => document.querySelectorAll('#calCellNotesAside li.cal-rev').length > 0", timeout=10000)
                    h = self.panel(page)["history"]
                    texts = [r["text"] for r in h["rows"] if r["text"]]
                    hidden = [r for r in h["rows"] if r["hidden"]]
                    reads = (persona == w) or (persona == {"De3": e, "De2": e, "Do2": w}[name])
                    if reads:
                        check(P, any(self.tag("D") in (t or "") for t in texts) and not hidden, f"D1 {persona}: the history of {name} should show its text: texts={a(texts[:2])} hidden={len(hidden)}")
                    else:
                        check(P, not texts and len(hidden) >= 1, f"D1 {persona}: the history of {name} leaks text to a non-author non-moderator: texts={a(texts[:2])} hidden={len(hidden)}")
                    page.click(ASIDE + " [data-act=closeHistory]")
                    ui.wait_fn(page, "() => !document.querySelector('#calCellNotesAside .cal-notes-history')", timeout=5000)
                self.close_panel(page)

    def d_actions_succeed(self, P):
        d, sc = self.d, self.scope
        w, e = PERSONAS["writer"], PERSONAS["author2"]
        with Section(P, "D2/every-offered-action-succeeds"):
            n = self.notes
            n["Dx1"] = self.new_note(e, sc, "header", d["d5"], 0, "D2 employee edit me", "Dx1")
            n["Dx2"] = self.new_note(e, sc, "header", d["d5"], 0, "D2 employee delete me", "Dx2")
            n["Dx3"] = self.new_note(w, sc, "header", d["d5"], 0, "D2 oren live", "Dx3")
            n["Dx4"] = self.new_note(e, sc, "header", d["d5"], 0, "D2 employee moderated", "Dx4")
            for persona, key in ((e, "d"), (w, "d")):
                page = self.page(persona, key)
                ui.goto(page, self.shifts_url())
                self.open_by_marker(page, "header", d["d5"])
                posts = PostWatch(page)
                try:
                    if persona == e:
                        self.start_edit(page, n["Dx1"])
                        page.fill("#calNoteText", self.tag("D2 employee edited"))
                        self.click_post(page, ASIDE + " [data-act=save]", "NoteEdit", 200, "D2 employee edit")
                        page.click(btn_sel(n["Dx2"], "delete"))
                        page.wait_for_selector(".modal--feedback.is-open", timeout=8000)
                        with page.expect_response(lambda r: r.request.method == "POST" and "/Annotations/NoteDelete" in r.url) as info:
                            page.click('.modal--feedback.is-open [data-action="ok"]')
                        check(P, info.value.status == 200, f"D2 {persona}: delete answered {info.value.status}")
                        ui.wait_fn(page, NOTE_DELETED_JS, arg=n["Dx2"], timeout=8000)
                        with page.expect_response(lambda r: r.request.method == "POST" and "/Annotations/NoteRestore" in r.url) as info:
                            page.click(btn_sel(n["Dx2"], "restore"))
                        check(P, info.value.status == 200, f"D2 {persona}: restore answered {info.value.status}")
                    else:
                        page.click(btn_sel(n["Dx4"], "delete"))
                        page.wait_for_selector(".modal--feedback.is-open", timeout=8000)
                        with page.expect_response(lambda r: r.request.method == "POST" and "/Annotations/NoteDelete" in r.url) as info:
                            page.click('.modal--feedback.is-open [data-action="ok"]')
                        check(P, info.value.status == 200, f"D2 {persona}: the moderator delete answered {info.value.status}")
                        ui.wait_fn(page, NOTE_DELETED_JS, arg=n["Dx4"], timeout=8000)
                        with page.expect_response(lambda r: r.request.method == "POST" and "/Annotations/NoteRestore" in r.url) as info:
                            page.click(btn_sel(n["Dx4"], "restore"))
                        check(P, info.value.status == 200, f"D2 {persona}: the moderator undo answered {info.value.status}")
                        self.start_edit(page, n["Dx3"])
                        page.fill("#calNoteText", self.tag("D2 oren edited"))
                        self.click_post(page, ASIDE + " [data-act=save]", "NoteEdit", 200, "D2 oren edit")
                    with page.expect_response(lambda r: "/Annotations/NoteHistory" in r.url) as info:
                        page.click(btn_sel(n["Dx3"] if persona == w else n["Dx1"], "history"))
                    check(P, info.value.status == 200, f"D2 {persona}: the offered History answered {info.value.status}")
                    self.settle_posts(posts)
                finally:
                    bad = [(p["route"], p["status"]) for p in posts.items if p["status"] is None or p["status"] >= 400]
                    check(P, not bad and len(posts.items) >= 3, f"D2 {persona}: an offered action did not succeed / was not sent: {[(p['route'], p['status']) for p in posts.items]}")
                    posts.stop()
                ui.wait_fn(page, "() => !!document.querySelector('#calCellNotesAside')", timeout=5000)
                self.close_panel(page)

    def d_forbidden_visible(self, P):
        """A cell the persona can read: a write the rules forbid is refused (4xx) and changes nothing."""
        d, sc = self.d, self.scope
        w, e, third = PERSONAS["writer"], PERSONAS["author2"], PERSONAS["third"]
        n = self.notes
        with Section(P, "D3/forbidden-writes-on-a-readable-cell"):
            snap = lambda name: {k: row_of(n[name])[k] for k in ("Text", "Version", "DeletedAt", "DeletionKind")}
            before = {name: snap(name) for name in ("Do1", "De1", "De2", "De3")}
            cases = [(e, "NoteEdit", {"noteId": n["Do1"], "text": "hacked", "baseVersion": row_of(n["Do1"])["Version"]}, "Do1"),
                     (e, "NoteDelete", {"noteId": n["Do1"]}, "Do1"),
                     (third, "NoteEdit", {"noteId": n["De1"], "text": "hacked", "baseVersion": row_of(n["De1"])["Version"]}, "De1"),
                     (third, "NoteDelete", {"noteId": n["De1"]}, "De1"),
                     (w, "NoteEdit", {"noteId": n["De1"], "text": "hacked", "baseVersion": row_of(n["De1"])["Version"]}, "De1"),
                     (w, "NoteRestore", {"noteId": n["De3"], "version": row_of(n["De3"])["Version"], "baseVersion": row_of(n["De3"])["Version"]}, "De3"),
                     (e, "NoteRestore", {"noteId": n["De2"], "version": row_of(n["De2"])["Version"], "baseVersion": row_of(n["De2"])["Version"]}, "De2"),
                     (third, "NoteRestore", {"noteId": n["De3"], "version": row_of(n["De3"])["Version"], "baseVersion": row_of(n["De3"])["Version"]}, "De3"),
                     (third, "NoteRestore", {"noteId": n["De2"], "version": row_of(n["De2"])["Version"], "baseVersion": row_of(n["De2"])["Version"]}, "De2")]
            for persona, route, body, name in cases:
                res = self.post(persona, route, body, deliberate=(400, 403, 404))
                check(P, res["status"] in (403, 404), f"D3: {persona} {route} on {name} answered {res['status']} (a forbidden write must be refused with 403/404)")
            after = {name: snap(name) for name in before}
            check(P, before == after, f"D3: a refused write changed a note: {a(before)} -> {a(after)}")

    def d_no_access(self, P):
        """Another desk / molecule: every read and write on a cell of the Shifts calendar of Oren answers like an unknown one."""
        d, sc = self.d, self.scope
        n = self.notes
        unknown_note = (db.scalar("SELECT COALESCE(MAX(Id), 0) FROM CalendarCellNotes") or 0) + 5000
        for persona in (PERSONAS["other"], PERSONAS["other_mod"]):
            with Section(P, f"D4/no-access-{persona}"):
                q_real = self.anchor_q(sc, "header", d["d4"], 0)
                q_unk = self.anchor_q("shifts:999:1", "header", d["d4"], 0)
                gets = [("Cell", q_real, q_unk), ("CellLabels", q_real, q_unk), ("CellFragment", q_real, q_unk),
                        ("Range", f"scope={sc}&from={d['d1']}&to={d['d6']}", f"scope=shifts:999:1&from={d['d1']}&to={d['d6']}")]
                for route, qr, qu in gets:
                    ref = self.get(persona, API + route + "?" + qu, deliberate=(404, 403))
                    got = self.get(persona, API + route + "?" + qr, deliberate=(404, 403))
                    diff = differences(ref, got)
                    check(P, not diff and got["status"] in (404, 403), f"D4 {persona}: GET {route} on a cell the persona may not read differs from an unknown scope: {diff}")
                ref = self.get(persona, API + f"NoteHistory?noteId={unknown_note}", deliberate=(404, 403))
                got = self.get(persona, API + f"NoteHistory?noteId={n['Do1']}", deliberate=(404, 403))
                check(P, not differences(ref, got) and got["status"] == 404, f"D4 {persona}: NoteHistory of a foreign note differs from an unknown id: {differences(ref, got)}")
                posts = [("NoteEdit", {"noteId": unknown_note, "text": "x", "baseVersion": 1}, {"noteId": n["De1"], "text": "x", "baseVersion": 1}),
                         ("NoteDelete", {"noteId": unknown_note}, {"noteId": n["De1"]}),
                         ("NoteRestore", {"noteId": unknown_note, "version": 1, "baseVersion": 1}, {"noteId": n["De3"], "version": 2, "baseVersion": row_of(n["De3"])["Version"]}),
                         ("Note", {"scope": "shifts:999:1", "kind": "header", "date": d["d4"], "target": 0, "text": "x"}, {"scope": sc, "kind": "header", "date": d["d4"], "target": 0, "text": "x"})]
                before = db.count("CalendarCellNotes")
                for route, unk, real in posts:
                    ref = self.post(persona, route, unk, deliberate=(404, 403, 400))
                    got = self.post(persona, route, real, deliberate=(404, 403, 400))
                    diff = differences(ref, got)
                    check(P, not diff and got["status"] in (404, 403), f"D4 {persona}: POST {route} on a foreign note / cell differs from an unknown one: {diff}")
                check(P, db.count("CalendarCellNotes") == before, f"D4 {persona}: a refused POST stored a note")
                # the Notes page: foreign molecule = unknown scope
                page = self.page(persona)
                ref = self.page_get(page, self.notes_url("shifts:999:1", "header", d["d4"], 0), deliberate=(404,))
                got = self.page_get(page, self.notes_url(sc, "header", d["d4"], 0), deliberate=(404,))
                check(P, not differences(ref, got) and got["status"] == 404, f"D4 {persona}: /Calendar/Notes of a foreign calendar differs from an unknown scope: {differences(ref, got)}")

    def d_team_gate(self, P):
        """The Team-only viewer (kabar_hir, desk Hir) of the Overview of desk Tzafona (1): the Team page lists some people, not all."""
        d = self.d
        i = self.ids
        t, w = PERSONAS["teamonly"], PERSONAS["writer"]
        with Section(P, "D5/team-projection-name-gate"):
            sc = "overview:1"
            hidden = [uid for uid in (61, 66) if db.scalar("SELECT COUNT(*) FROM Users WHERE Id = ?", (uid,))]
            if len(hidden) < 2:
                raise AssertionError("fixture missing: users 61 and 66 (hidden from the Team page) are not in the snapshot")
            listed = i.subject
            # the Team page's own list (the real source of truth of who is 'listed')
            page = self.page(t)
            ui.goto(page, f"/Calendar/Team?SelectedCompanyId={i.desk}&SelectedJobTypeId={i.jt}&Start={self.start}")
            team_rows = set(page.evaluate("() => Array.from(document.querySelectorAll('tr[data-row-id]')).map(r => r.getAttribute('data-row-id'))"))
            names = {uid: db.scalar("SELECT DisplayName FROM Users WHERE Id = ?", (uid,)) for uid in [listed] + hidden}
            self.ev.setdefault("d", {})["teamPageRows"] = len(team_rows)
            check(P, f"user-{listed}" in team_rows, f"D5: the Team page does not list user {listed} (the 'listed' control person); rows: {len(team_rows)}")
            for uid in hidden:
                check(P, f"user-{uid}" not in team_rows, f"D5: the Team page lists user {uid}, who was meant to be hidden from it: the fixture is wrong")
            n61 = self.new_note(w, sc, "person", d["d4"], hidden[0], "D5 note on a hidden person 61", "D5h1")
            n66 = self.new_note(w, sc, "person", d["d4"], hidden[1], "D5 note on a hidden person 66", "D5h2")
            n74 = self.new_note(w, sc, "person", d["d4"], listed, "D5 note on a listed person", "D5l")
            unk = 999999
            def lab(uid):
                return self.get(t, API + "CellLabels?" + self.anchor_q(sc, "person", d["d4"], uid), deliberate=(404, 403))
            r_listed, r61, r66, r_unk = lab(listed), lab(hidden[0]), lab(hidden[1]), lab(unk)
            check(P, r_listed["status"] == 200 and (r_listed["json"] or {}).get("row") == names[listed], f"D5: CellLabels of a listed person answered {r_listed['status']} {a((r_listed['json'] or {}).get('row'))}, expected {a(names[listed])}")
            for uid, r in ((hidden[0], r61), (hidden[1], r66)):
                check(P, not differences(r_unk, r), f"D5: CellLabels of the hidden person {uid} is distinguishable from an unknown id: {differences(r_unk, r)}")
                check(P, names[uid] not in (r["text"] or ""), f"D5: CellLabels of the hidden person {uid} names him")
            # the other reads of the same cells: hidden person vs unknown id
            for route in ("Cell", "CellFragment"):
                ref = self.get(t, API + route + "?" + self.anchor_q(sc, "person", d["d4"], unk), deliberate=(404, 403))
                for uid in hidden:
                    got = self.get(t, API + route + f"?" + self.anchor_q(sc, "person", d["d4"], uid), deliberate=(404, 403))
                    diff = differences(ref, got)
                    if diff:
                        self.finding("F-D-TEAM-ORACLE", "high", f"GET {route} of a person the Team page does not list answers differently from an unknown id for the Team-only viewer ({diff}): "
                                     f"an existence / text oracle (SEC-1 on ne/sec-1, known and not in this build).", where="D5")
                    check(P, not diff, f"D5: GET {route} of the hidden person {uid} is distinguishable from an unknown id: {diff}")
            for nid, uid in ((n61, hidden[0]), (n66, hidden[1])):
                ref = self.get(t, API + f"NoteHistory?noteId={unknown_note_id(self)}", deliberate=(404, 403))
                got = self.get(t, API + f"NoteHistory?noteId={nid}", deliberate=(404, 403))
                diff = differences(ref, got)
                if got["status"] == 200 and any(self.label in (r_.get("text") or "") for r_ in (got["json"] or [])):
                    self.finding("F-D-TEAM-HISTORY-LEAK", "high", "GET NoteHistory returns the revisions WITH THE TEXT of a note on a person the Team page does not list to the Team-only viewer (200, text in the body) while an unknown id answers 404 "
                                 "(NoteHistory.cshtml.cs: CanRead(note.Anchor) is true for the Team projection of any person; SEC-1 on ne/sec-1, not in this build).", where="D5")
                check(P, not diff, f"D5: NoteHistory of a note on the hidden person {uid} is distinguishable from an unknown id: {diff}")
                for route, body_u, body_r in (("NoteEdit", {"noteId": unknown_note_id(self), "text": "x", "baseVersion": 1}, {"noteId": nid, "text": "x", "baseVersion": 1}),
                                              ("NoteDelete", {"noteId": unknown_note_id(self)}, {"noteId": nid}),
                                              ("NoteRestore", {"noteId": unknown_note_id(self), "version": 1, "baseVersion": 1}, {"noteId": nid, "version": 1, "baseVersion": row_of(nid)["Version"]})):
                    ref = self.post(t, route, body_u, deliberate=(404, 403, 400))
                    got = self.post(t, route, body_r, deliberate=(404, 403, 400))
                    diff = differences(ref, got)
                    if ref["status"] != got["status"]:
                        self.finding("F-D-TEAM-WRITE-STATUS", "medium", f"POST {route} on a note of a person the Team page does not list answers {got['status']} to the Team-only viewer, an unknown note id answers {ref['status']}: "
                                     "the note's existence is revealed (SEC-1).", where="D5")
                    check(P, not diff, f"D5: POST {route} on a note of the hidden person {uid} is distinguishable from an unknown id: {diff}")
                    check(P, row_of(nid)["DeletedAt"] is None and row_of(nid)["Version"] == 1, f"D5: {route} by the Team-only viewer changed the hidden person's note")
            rng = self.get(t, API + f"Range?scope={sc}&from={d['d1']}&to={d['d6']}", deliberate=(404, 403))
            hidden_in_range = [c for c in ((rng["json"] or {}).get("cells") or []) if c.get("kind") == "person" and c.get("target") in hidden]
            if hidden_in_range:
                self.finding("F-D-TEAM-RANGE", "medium", f"GET Range for the Team-only viewer lists cells (with note counts) of people the Team page does not list ({len(hidden_in_range)} cells in the window): an existence oracle (SEC-1).", where="D5")
            check(P, not hidden_in_range, f"D5: GET Range for the Team-only viewer reports cells of hidden people: {a(hidden_in_range)}")
            # a listed person's note is readable, with every write flag off
            cell = self.get(t, API + "Cell?" + self.anchor_q(sc, "person", d["d4"], listed), deliberate=(404, 403))
            check(P, cell["status"] == 200 and any(x["id"] == n74 for x in (cell["json"] or {}).get("notes", [])), f"D5: the Team-only viewer cannot read the note of a listed person: {cell['status']}")
            flags = [(x.get("canEdit"), x.get("canDelete"), x.get("canRestore")) for x in (cell["json"] or {}).get("notes", [])]
            perms = (cell["json"] or {}).get("permissions") or {}
            check(P, all(not any(f) for f in flags) and not perms.get("canAddNote") and not perms.get("canWriteFreeText") and not perms.get("canOpenSource"), f"D5: the Team-only viewer is offered writes: {flags} {perms}")
            res = self.post(t, "Note", {"scope": sc, "kind": "person", "date": d["d4"], "target": listed, "text": "x"}, deliberate=(403, 404))
            check(P, res["status"] in (403, 404), f"D5: the Team-only viewer's POST Note answered {res['status']}")
            check(P, db.count("CalendarCellNotes", "Text = ?", ("x",)) == 0, "D5: the Team-only viewer stored a note")

    # ----------------------------------------------------------------------------------------------------------------
    # E - timestamps
    # ----------------------------------------------------------------------------------------------------------------
    FORMAT_JS = """([iso, lang, tz]) => new Intl.DateTimeFormat(lang, { dateStyle: 'medium', timeStyle: 'short', timeZone: tz }).format(new Date(iso))"""

    @staticmethod
    def db_utc(value):
        """``2026-12-12 23:49:26.39247`` (the DB, UTC) -> ``2026-12-12T23:49:26.39247Z``."""
        return str(value).replace(" ", "T") + ("" if str(value).endswith("Z") else "Z")

    def case_e(self):
        P = self.problems["E"]
        d, sc = self.d, self.scope
        w = PERSONAS["writer"]
        with Section(P, "E0/fixtures"):
            self.notes["Et1"] = self.new_note(w, sc, "header", d["d6"], 0, "E timestamp note", "Et1")
            cur = db.scalar("SELECT Version FROM CalendarCellNotes WHERE Id = ?", (self.notes["Et1"],))
            res = self.post(w, "NoteEdit", {"noteId": self.notes["Et1"], "text": self.tag("E timestamp note edited"), "baseVersion": cur})
            check(P, res["status"] == 200, f"E0: the fixture edit answered {res['status']}")
            raw = res["text"]
            check(P, re.search(r'"(createdAt|updatedAt)"\s*:\s*"[^"]*Z"', raw) is not None, f"E0: the NoteEdit response carries no UTC time with Z: {a(raw[:200])}")
        zones = (("America/Los_Angeles", "en-US", None), ("Asia/Kolkata", "he-IL", "he-IL"))
        for tz, lang, culture in zones:
            with Section(P, f"E1/local-time-{tz}"):
                key = "tz-" + tz.split("/")[0]
                page = self.page(w, key, culture=culture, timezone_id=tz, locale=lang)
                ui.goto(page, self.shifts_url())
                self.require_feature(page)
                s = self.open_by_marker(page, "header", d["d6"])
                nid = self.notes["Et1"]
                n = self.note_by_id(s, nid)
                dbrow = row_of(nid)
                created = self.db_utc(dbrow["CreatedAt"])
                updated = self.db_utc(dbrow["UpdatedAt"])
                html_lang = page.evaluate("() => document.documentElement.lang")
                want_created = page.evaluate(self.FORMAT_JS, [created, html_lang, tz])
                check(P, n is not None, f"E1 {tz}: the note is not listed")
                if n is None:
                    continue
                check(P, abs(ui_ms(page, n["time"]) - ui_ms(page, created)) < 2, f"E1 {tz}: time[datetime] {n['time']} is not the stored UTC {created}")
                check(P, n["timeText"] == want_created, f"E1 {tz}: the shown time is {a(n['timeText'])}, the stored UTC {created} in {tz} reads {a(want_created)}")
                want_updated = page.evaluate(self.FORMAT_JS, [updated, html_lang, tz])
                check(P, n["edited"] is not None and want_updated in (n["edited"] or ""), f"E1 {tz}: the edited stamp is {a(n['edited'])}, expected to hold {a(want_updated)}")
                # the machine's own zone must not leak in: the same instant read in the machine zone differs when the zones differ
                utc_text = page.evaluate(self.FORMAT_JS, [created, html_lang, "UTC"])
                if utc_text != want_created:
                    check(P, n["timeText"] != utc_text, f"E1 {tz}: the shown time equals the UTC reading {a(utc_text)} (UTC shown as local)")
                # history rows: the same rule
                page.click(btn_sel(nid, "history"))
                ui.wait_fn(page, "() => document.querySelectorAll('#calCellNotesAside li.cal-rev').length > 0", timeout=10000)
                h = self.panel(page)["history"]
                revs = {r["Version"]: self.db_utc(r["EditedAt"]) for r in db.q("SELECT Version, EditedAt FROM CalendarCellNoteRevisions WHERE CellNoteId = ?", (nid,))}
                for row_ in h["rows"]:
                    exp = revs.get(row_["version"])
                    check(P, exp is not None and abs(ui_ms(page, row_["time"]) - ui_ms(page, exp)) < 2, f"E1 {tz}: history version {row_['version']} datetime {row_['time']} != stored {exp}")
                    shown = page.evaluate("(v) => { const li = document.querySelector('#calCellNotesAside li.cal-rev[data-version=\"' + v + '\"] time'); return li ? li.textContent.trim() : null; }", row_["version"])
                    check(P, shown == page.evaluate(self.FORMAT_JS, [exp, html_lang, tz]), f"E1 {tz}: history version {row_['version']} shows {a(shown)}")
                self.close_panel(page)
                self.drop_page(w, key)          # a session in another culture / zone must not live on: each of its requests would store its culture as the user's language
        with Section(P, "E2/endpoints-send-utc"):
            nid = self.notes["Et1"]
            for label, res in (("Cell", self.api_cell(w, sc, "header", d["d6"], 0)), ("NoteHistory", self.get(w, API + f"NoteHistory?noteId={nid}"))):
                times = re.findall(r'"(?:createdAt|updatedAt|editedAt)"\s*:\s*"([^"]*)"', res["text"])
                check(P, times and all(t.endswith("Z") for t in times), f"E2: {label} sends times without Z: {a(times[:4])}")
            res = self.post(w, "Note", {"scope": sc, "kind": "header", "date": d["d6"], "target": 0, "text": self.tag("E2 created")})
            nid2 = ((res["json"] or {}).get("note") or {}).get("id")
            if nid2:
                self.note_ids.append(nid2)
            times = re.findall(r'"(?:createdAt|updatedAt)"\s*:\s*"([^"]*)"', res["text"])
            check(P, res["status"] == 201 and times and all(t.endswith("Z") for t in times), f"E2: POST Note sends times {a(times[:4])}")
            # the stored value really is UTC: within a few minutes of the host's UTC clock
            now_utc = page_utc_now(self)
            created = row_of(nid2)["CreatedAt"] if nid2 else None
            if created:
                delta = abs(ui_epoch(self.db_utc(created)) - now_utc)
                check(P, delta < 300, f"E2: the stored CreatedAt {created} is {delta:.0f}s from the host's UTC clock (not UTC?)")


def unknown_note_id(run):
    return (db.scalar("SELECT COALESCE(MAX(Id), 0) FROM CalendarCellNotes") or 0) + 5000


def ui_epoch(iso):
    import datetime
    iso = iso.rstrip("Z")
    if "." in iso:
        head, frac = iso.split(".")
        iso = head + "." + (frac + "000000")[:6]
    return datetime.datetime.fromisoformat(iso).replace(tzinfo=datetime.timezone.utc).timestamp()


def ui_ms(page, iso):
    return page.evaluate("(s) => new Date(s).getTime()", iso)


def page_utc_now(run):
    import datetime
    return datetime.datetime.now(datetime.timezone.utc).timestamp()
