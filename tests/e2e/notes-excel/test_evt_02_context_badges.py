"""EVT-02 phase B (D27, R-SYNC-2/3/8, AC 9): a context badge names WHICH assignment it is and opens its read-only details.

Switch ``FF_CALENDAR_ANNOTATIONS`` ON:
  * Shifts By Person: a chore badge reads ``"{Type} . {Title}"`` (U+00B7 with spaces; times stay after the title; an untyped chore reads its title), its tooltip
    (``title``) is the full name, it stays a non-removable Id 0 badge, and a click on its body opens EVT-04's read-only details of that person and day
    (``type=chore&scope=shifts:{mol}:{jt}&user=&date=``).  The duty badge does the same with ``type=duty``.
  * Chores: the shift commitment chip keeps its name, times and tooltip and opens the shift details, the HOME chip and the duty chip open theirs.
  * A badge never carries the assignment's note and never names another molecule's chore (EVT-01 scoping).
Switch OFF: today's badge (the type name alone, no tooltip, no ``data-details-*``), a click opens nothing, the endpoint answers 404.

So the test is RED on a build before EVT-02 (``run_isolated.ps1 -Build a9865aa``) and GREEN on the head; it runs on the ISOLATED instance and its database only.
It shares the page plumbing with ``test_evt_04_assignment_details`` through ``evt_details_kit``.  Known limits NOT tested as failures (deferred by the task):
a chip is not a keyboard tab stop, and on a touch device the bottom sheet captures cell taps before the popover can open.

Dana (``alhut1_tzafona``, desk 1, molecule 1 "Oren", Alhut) is the subject, Avi (``alhut2_tzafona``) owns the empty cell Quick Entry needs.  Fixtures (every row
carries the run label ``QA-evt02-<run id>``; ``d+n`` = ``n`` days after the first clean week's Sunday):

  chore types  Kitchen (molecule 1, ``DisplayName`` Kitchen), Hebrew (molecule 1, ``DisplayName`` = ``NameHe`` = "מטבח", so badge and popover read the same), and
               a molecule-2 type whose name is the label + Vault
  d+0  Dana  two chores in ONE cell: typed "Pantry run" and untyped "Sweep floor"
  d+1  Dana  typed "Night cleanup" with a note holding markup and quotes; a chore stamped molecule 2 (type Vault) that must stay invisible
  d+2  Dana  typed "Pot wash" 18:30-20:00; MORNING shift (assignment note "F note")
  d+3  Dana  typed chore with a 200-character title; Hakam duty with a note holding markup (``POST /Api/Calendar/QuickAddOnDuty``, which stores ``Notes``)
  d+4  Dana  typed with the Hebrew type, Hebrew title; MORNING shift (the x target)
  d+5  Dana  untyped chore whose title is markup + quotes; AFTERNOON shift (the trainee + target)
  d+6  Dana  a HOME row (the Chores HOME chip)

Cases (a section that fails or crashes is RECORDED and the run goes on, so a RED run lists everything that is wrong; a harness refusal, ``common.ConfigError``, aborts):

  A1  Badges (ON, Shifts By Person).  Exact text, ``title`` = the same text, no remove control, ``data-assignment-id=0``, ``data-details-type`` without
      ``data-details-id``; times after the title; Hebrew type and title; untyped = title (markup is TEXT); the 200-character title ellipsizes (computed
      ``text-overflow``, ``scrollWidth > clientWidth``) without widening its column while the tooltip keeps all 200 characters; the molecule-2 chore has no
      chip and "Vault" / the run label (the chores' notes) is nowhere in the grid or in ``GetShiftsData``.
  A2  Click (ON).  A click opens ONE read-only popover: title, type, assignee, the note as TEXT (no element, no script), no input and no button but close;
      request / answer = EVT-04's cell form; a cell with two chores lists both; the duty badge opens the duty details; Escape / close / outside close it;
      the live shift chip still opens its own details.  Writes (after the digest window): the x still removes a shift, the trainee + still adds and
      the trainee x removes, Quick Entry still opens on an empty cell.
  A3  Chores page, RTL, themes (ON).  The commitment chip keeps name, times and tooltip, has no x, opens the shift details; the HOME and duty chips open
      theirs; ``kabar_hir`` (he-IL) sees the same badges and a popover anchored to the chip's RIGHT edge; the text contrast of the badges is >= 4.5:1 in the light
      and the dark theme.
  A4  Switch OFF = today.  Before the switch was ever ON and again after it was ON and OFF: type name alone, no ``title``, no ``data-details-*``, a click opens
      nothing and sends no details request, the endpoint answers 404; the Chores commitment chip keeps its name, times and tooltip.
  A5  Personas.  ``emp_tz_alhut`` opens the same details exactly when the view is open to him; ``moladmin_ella`` (molecule 2) sees no molecule-1 title and gets
      404 for molecule 1; ``bv2.manager@test`` (Project 2) gets the same 404 as for a nonexistent scope; the cell form returns Dana's molecule-1 chores only
      (never the molecule-2 one).
  A6  Read-only.  Digests of ``Chores``, ``OnDuties``, ``ShiftAssignments`` and ``ShiftInstances`` are identical before the first and after the last READ; no native
      dialog and no uncaught page error.

Product rows (chores, shifts, the duty) go in through the app's own endpoints; a raw labelled write is used only for what the product cannot create (the chore types, the
other molecule's chore, the HOME row, the chore times, the assignment note).  The initial switch state is put back; every fixture row is removed again (the app's own
ClearAssignment / DeleteChore / DeleteOnDuty first, then labelled deletes); a left-over
row or a changed table count fails the run.  Evidence: ``test_evt_02_context_badges_evidence.json`` (+ ``..._views.json``) and the screenshots.

Opt-in (``DEFAULT = False``): ``run_e2e.py --only "evt_02*"``.
"""
import json
import os

import common
import db
import scn
import ui
from evt_details_kit import ENDPOINT, DetailsRun, has_table, norm, now_text, resx
from fixtures import make_second_tenant
from probe_kit import Section, check

TAGS = ("evt-02", "ac-9", "badges", "details")
DEFAULT = False

SEP = " · "          # the badge's separator: U+00B7 with a space on both sides
LONG_TITLE = "LONG-" + "abcdefghij" * 19 + "XYZ12"                       # 200 characters, no space (a space would let the browser wrap)
RAW_TITLE = '<b>un</b> & "q"'
HEB_TITLE = "ניקוי מטבח"
HEB_TYPE = "מטבח"

CONTRAST_JS = r"""([row, date, text, theme]) => {
  const root = document.documentElement, was = root.getAttribute('data-theme');
  if (theme) root.setAttribute('data-theme', theme);
  const parse = (s) => { let m = s.match(/^rgba?\(([^)]+)\)$/);
    if (m) { const p = m[1].split(/[ ,\/]+/).filter(Boolean).map(Number); return [p[0], p[1], p[2], p.length > 3 ? p[3] : 1]; }
    m = s.match(/^color\(srgb ([^)]+)\)$/);
    if (m) { const p = m[1].split(/[ \/]+/).filter(Boolean).map(Number); return [p[0] * 255, p[1] * 255, p[2] * 255, p.length > 3 ? p[3] : 1]; }
    return null; };
  const lum = (c) => { const f = (v) => { v /= 255; return v <= 0.03928 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4); }; return 0.2126 * f(c[0]) + 0.7152 * f(c[1]) + 0.0722 * f(c[2]); };
  const bgOf = (el) => { const layers = []; let e = el; while (e) { const c = parse(getComputedStyle(e).backgroundColor); if (c && c[3] > 0) { layers.push(c); if (c[3] >= 1) break; } e = e.parentElement; }
    let base = [255, 255, 255]; for (let i = layers.length - 1; i >= 0; i--) { const l = layers[i]; base = [l[0] * l[3] + base[0] * (1 - l[3]), l[1] * l[3] + base[1] * (1 - l[3]), l[2] * l[3] + base[2] * (1 - l[3])]; } return base; };
  const cell = document.querySelector('.excel-calendar__cell[data-row-id="' + row + '"][data-date="' + date + '"]');
  const chip = cell && Array.from(cell.querySelectorAll('.excel-calendar__assignment')).find(a => ((a.querySelector('.excel-calendar__assignment-name') || a).textContent || '').trim() === text);
  let out = null;
  if (chip) { const n = chip.querySelector('.excel-calendar__assignment-name') || chip; const fg = parse(getComputedStyle(n).color), bg = bgOf(n);
    const fgc = fg ? [fg[0] * fg[3] + bg[0] * (1 - fg[3]), fg[1] * fg[3] + bg[1] * (1 - fg[3]), fg[2] * fg[3] + bg[2] * (1 - fg[3])] : null;
    const l1 = fgc ? lum(fgc) : null, l2 = lum(bg);
    out = { fg: fgc && fgc.map(Math.round), bg: bg.map(Math.round), ratio: fgc ? Math.round((Math.max(l1, l2) + 0.05) / (Math.min(l1, l2) + 0.05) * 100) / 100 : null }; }
  if (theme) { if (was === null) root.removeAttribute('data-theme'); else root.setAttribute('data-theme', was); }
  return out; }"""

ELLIPSIS_JS = r"""([row, date, text]) => {
  const cell = document.querySelector('.excel-calendar__cell[data-row-id="' + row + '"][data-date="' + date + '"]'); if (!cell) return null;
  const chip = Array.from(cell.querySelectorAll('.excel-calendar__assignment')).find(a => ((a.querySelector('.excel-calendar__assignment-name') || a).textContent || '').trim() === text);
  if (!chip) return null;
  const n = chip.querySelector('.excel-calendar__assignment-name'), cs = getComputedStyle(n);
  const widths = Array.from(cell.parentElement.querySelectorAll('td.excel-calendar__cell')).map(td => Math.round(td.getBoundingClientRect().width * 10) / 10);
  const cr = cell.getBoundingClientRect(), ar = chip.getBoundingClientRect();
  const sorted = widths.slice().sort((a, b) => a - b), median = sorted[Math.floor(sorted.length / 2)];
  return { textOverflow: cs.textOverflow, overflow: cs.overflow, whiteSpace: cs.whiteSpace, scrollW: n.scrollWidth, clientW: n.clientWidth, widths, own: Math.round(cr.width * 10) / 10, median,
           leftInset: Math.round((ar.left - cr.left) * 10) / 10, rightInset: Math.round((cr.right - ar.right) * 10) / 10 }; }"""

GRID_HTML_JS = "() => { const g = document.querySelector('.excel-calendar'); return g ? g.outerHTML : null; }"

# where a badge's text sits against the box that clips it (a Range ignores the clipping): the FIRST and the LAST character of the text are measured against the name box, so
# "head cut" (the first character is outside the box) is told from "tail cut" (the normal ellipsis, whatever the direction of the run)
CLIP_JS = r"""([row, date, text]) => {
  const cell = document.querySelector('.excel-calendar__cell[data-row-id="' + row + '"][data-date="' + date + '"]'); if (!cell) return null;
  const chip = Array.from(cell.querySelectorAll('.excel-calendar__assignment')).find(a => ((a.querySelector('.excel-calendar__assignment-name') || a).textContent || '').trim() === text);
  if (!chip) return null;
  const n = chip.querySelector('.excel-calendar__assignment-name') || chip, cs = getComputedStyle(n), range = document.createRange(); range.selectNodeContents(n);
  const tr = range.getBoundingClientRect(), nr = n.getBoundingClientRect();
  const walker = document.createTreeWalker(n, NodeFilter.SHOW_TEXT), nodes = []; while (walker.nextNode()) { if (walker.currentNode.nodeValue.trim()) nodes.push(walker.currentNode); }
  const charRect = (node, at) => { const r = document.createRange(); r.setStart(node, at); r.setEnd(node, at + 1); return r.getBoundingClientRect(); };
  const outside = (r) => r.left < nr.left - 0.5 || r.right > nr.right + 0.5;
  const first = nodes.length ? charRect(nodes[0], nodes[0].nodeValue.search(/\S/)) : null;
  const lastNode = nodes.length ? nodes[nodes.length - 1] : null, last = lastNode ? charRect(lastNode, lastNode.nodeValue.replace(/\s+$/, '').length - 1) : null;
  const strongRtl = /[\u0590-\u08FF]/.test(n.textContent || ''), strongLtr = /[A-Za-z]/.test(n.textContent || '');
  return { dir: cs.direction, textAlign: cs.textAlign, textOverflow: cs.textOverflow, scrollW: n.scrollWidth, clientW: n.clientWidth, overflowing: n.scrollWidth > n.clientWidth,
           textLeft: Math.round(tr.left * 10) / 10, textRight: Math.round(tr.right * 10) / 10, boxLeft: Math.round(nr.left * 10) / 10, boxRight: Math.round(nr.right * 10) / 10,
           clippedLeft: tr.left < nr.left - 0.5, clippedRight: tr.right > nr.right + 0.5, script: strongLtr && !strongRtl ? 'latin' : (strongRtl ? 'hebrew' : 'other'),
           headCut: first ? outside(first) : null, tailCut: last ? outside(last) : null, text: (n.textContent || '').trim() }; }"""


class Run(DetailsRun):
    def __init__(self, ctx):
        super().__init__(ctx, "evt02", "evt02")
        L = self.label
        self.trainee = db.user_id("trainee_alhut")
        self.avi = self.ids.subject2
        self.company = db.scalar("SELECT CompanyId FROM Users WHERE Id = ?", (self.dana,))
        self.problems = {c: [] for c in ("A1", "A2", "A3", "A4", "A5", "A6", "setup")}
        self.rows = {}                       # key -> {"chore": id} | {"assignment": id, "instance": id} | {"duty": id} | {"instance": id}
        self.types = {}                      # key -> chore type id
        self.titles = {"pantry": "Pantry run", "sweep": "Sweep floor", "night": "Night cleanup", "pot": "Pot wash", "long": LONG_TITLE, "heb": HEB_TITLE,
                       "raw": RAW_TITLE, "vault": f"{L}-VAULT-chore"}
        self.chore_notes = {k: f"{L} note {k}" for k in self.titles}
        self.chore_notes["night"] = f'{L} note <b>x</b> & "q"'
        self.f_note = "EVT02 F shift note 'q'"
        self.duty_note = f"{L} duty note <b>d</b> & \"q\""
        self.mode_floor = None
        self.second = None

    # ---- expected badge texts ----------------------------------------------------------------------------------------
    def expectations(self, on):
        """(key, day offset, badge text) of every chore badge on Dana's By Person row."""
        if on:
            return [("pantry", 0, f"Kitchen{SEP}Pantry run"), ("sweep", 0, "Sweep floor"), ("night", 1, f"Kitchen{SEP}Night cleanup"),
                    ("pot", 2, f"Kitchen{SEP}Pot wash 18:30-20:00"), ("long", 3, f"Kitchen{SEP}{LONG_TITLE}"), ("heb", 4, f"{HEB_TYPE}{SEP}{HEB_TITLE}"), ("raw", 5, RAW_TITLE)]
        return [("pantry", 0, "Kitchen"), ("sweep", 0, "Sweep floor"), ("night", 1, "Kitchen"), ("pot", 2, "Kitchen 18:30-20:00"), ("long", 3, "Kitchen"),
                ("heb", 4, HEB_TYPE), ("raw", 5, RAW_TITLE)]

    # ---- fixtures ---------------------------------------------------------------------------------------------------
    def product_flow(self):
        i = self.ids
        page = self.page("moladmin_oren")
        ui.goto_actor_page(page, f"?Start={self.start}&Mode=user&MoleculeId={i.mol}&JobTypeId={i.jt}&Tab=0")

        def ctype(key, mol, name, display, name_he, color):
            _, tid = db.fixture_write(
                "INSERT INTO ChoreTypes (MoleculeId, Name, DisplayName, NameHe, Color, IsActive, SortOrder, CreatedAt, CreatedByUserId, DefaultWeightMinutes) VALUES (?, ?, ?, ?, ?, 1, 0, ?, ?, 480)",
                (mol, f"{self.label}-{key}", display, name_he, color, now_text(), self.creator), label=self.label)
            self.types[key] = tid

        ctype("kitchen", i.mol, "kitchen", "Kitchen", None, "#3B82F6")
        ctype("heb", i.mol, "heb", HEB_TYPE, HEB_TYPE, "#10B981")
        ctype("vault", i.mol2, "vault", f"{self.label}-Vault", None, "#F59E0B")

        def chore(key, day, type_key):
            body = {"date": self.w.d(day), "assigneeId": self.dana, "title": self.titles[key], "notes": self.chore_notes[key], "moleculeId": i.mol}
            if type_key:
                body["choreTypeId"] = self.types[type_key]
            res = scn.post_override(page, "/Api/Calendar/QuickAddChore", body)
            row = db.q("SELECT Id FROM Chores WHERE Notes = ?", (self.chore_notes[key],))
            if res["status"] != 200 or len(row) != 1:
                raise AssertionError(f"QuickAddChore {key}: {res}, rows {row}")
            self.rows[key] = {"chore": row[0]["Id"]}

        chore("pantry", 0, "kitchen")
        chore("sweep", 0, None)
        chore("night", 1, "kitchen")
        chore("pot", 2, "kitchen")
        chore("long", 3, "kitchen")
        chore("heb", 4, "heb")
        chore("raw", 5, None)

        def shift(key, st, day):
            res = scn.post_override(page, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": st, "date": self.w.d(day), "userId": self.dana})
            row = db.q("SELECT a.Id AS assignment, a.ShiftInstanceId AS instance FROM ShiftAssignments a JOIN ShiftInstances si ON si.Id = a.ShiftInstanceId "
                       "WHERE a.UserId = ? AND si.ShiftTypeId = ? AND si.WorkDate = ?", (self.dana, st, self.w.d(day)))
            if res["status"] != 200 or len(row) != 1:
                raise AssertionError(f"AssignEmployee {key}: {res}, rows {row}")
            self.rows[key] = {"assignment": row[0]["assignment"], "instance": row[0]["instance"]}

        shift("F", i.st_morning, 2)
        shift("R", i.st_morning, 4)
        shift("G", i.st_afternoon, 5)
        # the Hakam duty with a markup note: the product's own endpoint (QuickAddOnDuty stores ``Notes``, limit 1000)
        res = scn.post_override(page, "/Api/Calendar/QuickAddOnDuty", {"date": self.w.d(3), "assigneeId": self.dana, "onDutyType": 0, "notes": self.duty_note})
        row = db.q("SELECT Id, Notes FROM OnDuties WHERE UserId = ? AND Date = ? AND Type = 0 AND CanceledAt IS NULL", (self.dana, self.w.d(3)))
        if res["status"] != 200 or len(row) != 1:
            raise AssertionError(f"QuickAddOnDuty duty: {res}, rows {row}")
        self.rows["E"] = {"duty": row[0]["Id"]}
        if "<b>d</b>" not in (row[0]["Notes"] or ""):
            raise AssertionError(f"QuickAddOnDuty duty: the product did not keep the markup note as sent (stored {row[0]['Notes']!r}) - the markup-as-text checks would be vacuous")

    def insert_fixtures(self):
        i = self.ids
        db.fixture_write("UPDATE Chores SET StartTime = '18:30:00', EndTime = '20:00:00' WHERE Id = ? AND Notes = ?", (self.rows["pot"]["chore"], self.chore_notes["pot"]), label=self.label)
        db.fixture_write("UPDATE ShiftAssignments SET Note = ? WHERE Id = ?", (self.f_note, self.rows["F"]["assignment"]), label=self.label)
        _, vault = db.fixture_write(
            "INSERT INTO Chores (CompanyId, MoleculeId, UserId, Date, Title, WeightMinutes, CreatedBy, CreatedAt, ChoreTypeId, Notes) VALUES (?, ?, ?, ?, ?, 480, ?, ?, ?, ?)",
            (self.company, i.mol2, self.dana, self.w.d(1), self.titles["vault"], self.creator, now_text(), self.types["vault"], self.chore_notes["vault"]), label=self.label)
        self.rows["vault"] = {"chore": vault}
        home_type = db.scalar("SELECT Id FROM ShiftTypes WHERE Key = 'HOME' AND MoleculeId = ?", (i.mol,))
        if home_type is None:
            raise common.ConfigError(f"molecule {i.mol} has no HOME shift type")
        _, inst = db.fixture_write("INSERT INTO ShiftInstances (CompanyId, Concurrency, IsDetached, Name, ShiftTypeId, StaffingRequired, UpdatedAt, WorkDate) VALUES (?, 0, 0, ?, ?, 1, ?, ?)",
                                   (self.company, f"{self.label}-home", home_type, now_text(), self.w.d(6)), label=self.label)
        self.rows["H"] = {"instance": inst}          # registered first: a failing next insert must not leave the instance behind
        _, asg = db.fixture_write(f"INSERT INTO ShiftAssignments (CompanyId, CreatedAt, IsTraineeShift, Note, ShiftInstanceId, UserId) VALUES (?, ?, 0, NULL, ?, ?) /* {self.label} */",
                                  (self.company, now_text(), inst, self.dana), label=self.label)
        self.rows["H"]["assignment"] = asg
        self.evidence["fixtures"] = {k: dict(v) for k, v in self.rows.items()}
        self.evidence["choreTypes"] = dict(self.types)

    def remove_fixtures(self):
        answers = []
        try:
            page = self.page("moladmin_oren")
            ui.goto_actor_page(page, "?Mode=user")
            for key, row in self.rows.items():
                if key in ("F", "R", "G") and db.count("ShiftAssignments", "Id = ?", (row["assignment"],)):
                    answers.append({"clear": key, **scn.brief(ui.api_post(page, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": row["assignment"]}))})
                if "chore" in row and key != "vault" and db.count("Chores", "Id = ? AND CanceledAt IS NULL", (row["chore"],)):
                    answers.append({"delete": key, **scn.brief(ui.api_post(page, "/Api/Calendar/DeleteChore", {"id": row["chore"]}))})
                if "duty" in row and db.count("OnDuties", "Id = ? AND CanceledAt IS NULL", (row["duty"],)):
                    answers.append({"deleteDuty": key, **scn.brief(ui.api_post(page, "/Api/Calendar/DeleteOnDuty", {"id": row["duty"]}))})
        except Exception as ex:  # noqa: BLE001 - recorded: the labelled deletes below still run
            answers.append({"appCleanupFailed": f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:200]}"})
        for row in self.rows.values():
            if "chore" in row:
                db.fixture_write("DELETE FROM Chores WHERE Id = ?", (row["chore"],), label=self.label)
            if "instance" in row:
                db.fixture_write("DELETE FROM ShiftInstances WHERE Id = ?", (row["instance"],), label=self.label)
            if "duty" in row:
                db.fixture_write("DELETE FROM OnDuties WHERE Id = ?", (row["duty"],), label=self.label)
        for tid in self.types.values():
            db.fixture_write("DELETE FROM ChoreTypes WHERE Id = ?", (tid,), label=self.label)
        if self.mode_floor is not None:
            db.fixture_write("DELETE FROM UserCalendarModePreferences WHERE UserId = ? AND Id > ?", (self.creator, self.mode_floor), label=self.label)
        self.evidence["cleanupAnswers"] = answers
        return {"chores": db.count("Chores", "Notes LIKE ?", (f"{self.label}%",)) + sum(db.count("Chores", "Id = ?", (r["chore"],)) for r in self.rows.values() if "chore" in r),
                "duties": db.count("OnDuties", "Notes LIKE ?", (f"{self.label}%",)),
                "assignments": sum(db.count("ShiftAssignments", "Id = ?", (r["assignment"],)) for r in self.rows.values() if "assignment" in r),
                "instances": sum(db.count("ShiftInstances", "Id = ?", (r["instance"],)) for r in self.rows.values() if "instance" in r),
                "choreTypes": db.count("ChoreTypes", "Name LIKE ?", (f"{self.label}%",)),
                "modePreferences": db.count("UserCalendarModePreferences", "UserId = ? AND Id > ?", (self.creator, self.mode_floor)) if self.mode_floor is not None else 0}

    # ---- helpers -------------------------------------------------------------------------------------------------------
    def row(self):
        return f"user-{self.dana}"

    def badge(self, page, date, text, kind="chore"):
        """The context badge (Id 0) of Dana's By Person row with exactly this text, or None."""
        for c in self.chips(page, self.row(), date):
            if c["assignmentId"] == "0" and c["text"] == text and (kind is None or c["detailsType"] == kind or c["detailsType"] is None):
                return c
        return None

    def cell_texts(self, page, date):
        return [c["text"] for c in self.chips(page, self.row(), date)]

    def a1(self):
        cp = self.problems["A1"]
        with Section(cp, "A1/badges"):
            html, grid = self.open_view("moladmin_oren", "user", tag="on/oren/user")
            page = self.page("moladmin_oren")
            check(cp, grid["enabled"], f"A1: the grid root carries no data-annotations-enabled with the switch on: {grid}")
            for key, day, text in self.expectations(True):
                date = self.w.d(day)
                texts = self.cell_texts(page, date)
                chip = self.badge(page, date, text, kind=None)
                if not check(cp, chip is not None, f"A1 {key}: no badge reading {text[:70]!r} in Dana's {date} cell (chips: {[t[:50] for t in texts]})"):
                    continue
                check(cp, chip["title"] == text, f"A1 {key}: tooltip {chip['title']!r}, expected the full name {text[:70]!r}")
                check(cp, not chip["remove"], f"A1 {key}: the badge has a remove control")
                check(cp, chip["detailsType"] == "chore" and chip["detailsId"] is None, f"A1 {key}: data-details-type={chip['detailsType']!r} data-details-id={chip['detailsId']!r}, expected chore / no id")
                check(cp, not chip["plus"] and not chip["commitment"], f"A1 {key}: the badge carries a trainee + or the commitment class")
            ui.reveal_row(page, self.row())
            page.locator(f'tr[data-row-id="{self.row()}"]').first.screenshot(path=os.path.join(common.evid_dir(), "evt02_A1_badges_en.png"))     # Dana's row, badges in view (review M-3)
            self.evidence["shots"].append("evt02_A1_badges_en.png")
        with Section(cp, "A1/long-title"):
            page = self.page("moladmin_oren")
            text = f"Kitchen{SEP}{LONG_TITLE}"
            facts = page.evaluate(ELLIPSIS_JS, [self.row(), self.w.d(3), text])
            if check(cp, facts is not None, "A1 long: the 200-character badge is missing"):
                self.evidence["observations"].append({"longTitle": facts})
                check(cp, facts["textOverflow"] == "ellipsis" and facts["scrollW"] > facts["clientW"], f"A1 long: not ellipsized: {facts}")
                check(cp, facts["own"] <= facts["median"] + 1.5, f"A1 long: the cell grew with the long title: its width {facts['own']} vs the row's median {facts['median']} ({facts['widths']})")
                check(cp, facts["leftInset"] >= -0.5 and facts["rightInset"] >= -0.5, f"A1 long: the badge sticks out of its cell: {facts}")
                chip = self.badge(page, self.w.d(3), text, kind=None)
                check(cp, chip is not None and LONG_TITLE in (chip["title"] or ""), "A1 long: the tooltip does not hold all 200 characters of the title")
                ui.reveal_row(page, self.row())
                page.locator(ui.cell_selector(self.row(), self.w.d(3))).screenshot(path=os.path.join(common.evid_dir(), "evt02_A1_long_title_cell.png"))
        with Section(cp, "A1/other-molecule"):
            page = self.page("moladmin_oren")
            html = page.evaluate(GRID_HTML_JS) or ""
            vault_label = f"{self.label}-Vault"
            check(cp, not self.badge_with_text(page, self.w.d(1), "Vault") and "Vault" not in html and self.titles["vault"] not in html,
                  f"A1 other molecule: the molecule-2 chore / type is in Dana's By Person grid (d+1 chips: {self.cell_texts(page, self.w.d(1))})")
            check(cp, self.label not in html, "A1 notes: the run label (every chore's note) is in the grid: a badge imported the assignment note")
            check(cp, self.cell_texts(page, self.w.d(1)) == [f"Kitchen{SEP}Night cleanup"], f"A1 other molecule: Dana's d+1 cell holds {self.cell_texts(page, self.w.d(1))}, expected only the molecule-1 badge")
            got = self.get(page, f"/Api/Calendar/GetShiftsData?moleculeId={self.ids.mol}&jobTypeId={self.ids.jt}&startDate={self.w.d(0)}&endDate={self.w.d(6)}")
            self.evidence["observations"].append({"getShiftsData": [got["status"], got["ct"], len(got["text"])]})
            if check(cp, got["status"] == 200, f"A1 GetShiftsData: HTTP {got['status']}"):
                check(cp, "Vault" not in got["text"] and self.titles["vault"] not in got["text"] and vault_label not in got["text"],
                      "A1 GetShiftsData: the molecule-2 chore / type is in the data the grid refreshes from")
                check(cp, self.label not in got["text"], "A1 GetShiftsData: the run label (a chore note) is in the grid data")

    def badge_with_text(self, page, date, needle):
        return [c for c in self.chips(page, self.row(), date) if needle in c["text"]]

    def a2(self):
        """Clicks (reads)."""
        cp = self.problems["A2"]
        i = self.ids
        scope = f"shifts:{i.mol}:{i.jt}"
        en = {k: resx(k, "en-US") for k in ("Chore", "Assignee", "Date", "Time", "Note", "Close", "Hakam", "Shift")}
        with Section(cp, "A2/served-script"):
            self.check_served_script(cp, "A2")
        self.open_view("moladmin_oren", "user")
        page = self.page("moladmin_oren")
        row = self.row()

        def click_badge(label, day, text, want_type, want_items):
            date = self.w.d(day)
            chip = self.badge(page, date, text, kind=None)
            if not check(cp, chip is not None, f"A2 {label}: no badge {text[:60]!r}"):
                return None
            self.mark_opener(page, row, date, chip["i"])
            mark = len(self.requests)
            try:
                got = self.open_details(page, row, date, chip["i"])
            except Exception as ex:  # noqa: BLE001 - a click that opens nothing is the finding
                cp.append(f"A2 {label}: a click on the badge sent no details request / opened no popover ({type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]})")
                return None
            want_q = f"type={want_type}&scope={scope.replace(':', '%3A')}&user={self.dana}&date={date}"
            check(cp, want_q in got["url"].replace("%3a", "%3A"), f"A2 {label}: request {got['url']!r}, expected the query {want_q!r}")
            check(cp, got["status"] == 200 and (got["cc"] or "").lower() == "no-store", f"A2 {label}: HTTP {got['status']} Cache-Control {got['cc']!r}")
            items = (got["json"] or {}).get("items") or []
            check(cp, len(items) == want_items, f"A2 {label}: the answer lists {len(items)} item(s), expected {want_items}")
            pop = got["pop"]
            if not check(cp, pop is not None and len(pop["items"]) == want_items, f"A2 {label}: the popover shows {pop and len(pop['items'])} section(s), expected {want_items}"):
                return None
            check(cp, pop["role"] == "dialog" and not pop["inputs"] and len(pop["buttons"]) == 1, f"A2 {label}: popover is not read-only: inputs {pop['inputs']}, buttons {pop['buttons']}")
            check(cp, not self.writes_since(mark), f"A2 {label}: opening the popover wrote: {self.writes_since(mark)}")
            return got

        with Section(cp, "A2/night"):
            got = click_badge("night", 1, f"Kitchen{SEP}Night cleanup", "chore", 1)
            if got:
                it, ui_item = got["json"]["items"][0], got["pop"]["items"][0]
                check(cp, it["id"] == self.rows["night"]["chore"] and it["title"] == "Night cleanup" and ui_item["title"] == "Night cleanup", f"A2 night: item {it}")
                check(cp, it.get("typeName") == "Kitchen" and ui_item["facts"].get(en["Chore"]) == "Kitchen", f"A2 night: type {it.get('typeName')!r} / facts {ui_item['facts']}")
                check(cp, ui_item["facts"].get(en["Assignee"]) == self.dana_name and ui_item["facts"].get(en["Date"]) == self.w.d(1), f"A2 night: facts {ui_item['facts']}")
                check(cp, it.get("note") == self.chore_notes["night"] == ui_item["note"], f"A2 night: note {ui_item['note']!r}")
                check(cp, got["pop"]["elementsInNotes"] == 0 and got["pop"]["scripts"] == 0 and "&lt;b&gt;" in (ui_item["noteHtml"] or ""),
                      f"A2 night: the note's markup became elements: {got['pop']['elementsInNotes']} element(s), innerHTML {(ui_item['noteHtml'] or '')[:100]!r}")
                check(cp, self.vault_absent(got), "A2 night: the molecule-2 chore is in the answer")
                self.shot(page, "A2_night_popover_en")
                self.close_mechanics(cp, "night badge", page, row, self.w.d(1), self.badge(page, self.w.d(1), f"Kitchen{SEP}Night cleanup", kind=None)["i"], "user")
        with Section(cp, "A2/two-chores"):
            got = click_badge("two chores", 0, f"Kitchen{SEP}Pantry run", "chore", 2)
            if got:
                titles = sorted(x["title"] for x in got["pop"]["items"])
                check(cp, titles == sorted([self.titles["pantry"], self.titles["sweep"]]), f"A2 two chores: the sections are {titles}")
                page.keyboard.press("Escape")
        with Section(cp, "A2/times"):
            got = click_badge("pot", 2, f"Kitchen{SEP}Pot wash 18:30-20:00", "chore", 1)
            if got:
                check(cp, got["pop"]["items"][0]["facts"].get(en["Time"]) == "18:30–20:00", f"A2 pot: facts {got['pop']['items'][0]['facts']}")
                page.keyboard.press("Escape")
        with Section(cp, "A2/hebrew"):
            got = click_badge("hebrew", 4, f"{HEB_TYPE}{SEP}{HEB_TITLE}", "chore", 1)
            if got:
                ui_item = got["pop"]["items"][0]
                check(cp, ui_item["title"] == HEB_TITLE and ui_item["facts"].get(en["Chore"]) == HEB_TYPE, f"A2 hebrew: title {ui_item['title']!r}, facts {ui_item['facts']}")
                page.keyboard.press("Escape")
        with Section(cp, "A2/markup-title"):
            got = click_badge("markup title", 5, RAW_TITLE, "chore", 1)
            if got:
                ui_item = got["pop"]["items"][0]
                check(cp, ui_item["title"] == RAW_TITLE, f"A2 markup title: the popover title is {ui_item['title']!r}")
                tag_children = page.evaluate("() => document.querySelectorAll('.assignment-details__title *').length")
                check(cp, tag_children == 0, f"A2 markup title: the title holds {tag_children} element(s)")
                page.keyboard.press("Escape")
        with Section(cp, "A2/duty"):
            date = self.w.d(3)
            duty = next((c for c in self.chips(page, row, date) if c["assignmentId"] == "0" and c["detailsType"] == "duty"), None)
            if check(cp, duty is not None, f"A2 duty: no duty badge in Dana's d+3 cell (chips {self.cell_texts(page, date)})"):
                check(cp, not duty["remove"] and duty["detailsId"] is None, f"A2 duty: remove {duty['remove']}, details id {duty['detailsId']!r}")
                self.mark_opener(page, row, date, duty["i"])
                try:
                    got = self.open_details(page, row, date, duty["i"])
                except Exception as ex:  # noqa: BLE001
                    cp.append(f"A2 duty: a click on the duty badge opened nothing ({type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]})")
                else:
                    check(cp, f"type=duty&scope={scope.replace(':', '%3A')}&user={self.dana}&date={date}" in got["url"].replace("%3a", "%3A"), f"A2 duty: request {got['url']!r}")
                    ui_item = ((got["pop"] or {}).get("items") or [None])[0]
                    if check(cp, ui_item is not None, "A2 duty: no popover item"):
                        check(cp, ui_item["title"] == en["Hakam"] and ui_item["note"] == self.duty_note, f"A2 duty: title {ui_item['title']!r}, note {ui_item['note']!r}")
                        check(cp, got["pop"]["elementsInNotes"] == 0, "A2 duty: the duty note's markup became elements")
                    page.keyboard.press("Escape")
        with Section(cp, "A2/live-shift"):
            date = self.w.d(2)
            chip = next((c for c in self.chips(page, row, date) if c["assignmentId"] == str(self.rows["F"]["assignment"])), None)
            if check(cp, chip is not None and chip["detailsType"] == "shift" and chip["detailsId"] == str(self.rows["F"]["assignment"]), f"A2 live shift: the F chip {chip}"):
                got = self.open_details(page, row, date, chip["i"])
                it = ((got["json"] or {}).get("items") or [{}])[0]
                check(cp, f"type=shift&scope={scope.replace(':', '%3A')}&id={self.rows['F']['assignment']}" in got["url"].replace("%3a", "%3A") and it.get("id") == self.rows["F"]["assignment"] and it.get("note") == self.f_note,
                      f"A2 live shift: request {got['url']!r}, item {it}")
                page.keyboard.press("Escape")

    def vault_absent(self, got):
        text = json.dumps(got["json"], ensure_ascii=False)
        return "Vault" not in text and self.titles["vault"] not in text

    def a2_writes(self):
        """x, trainee + / x, Quick Entry still work (writes)."""
        cp = self.problems["A2"]
        page = self.page("moladmin_oren")
        row = self.row()
        if has_table("UserCalendarModePreferences"):
            self.mode_floor = db.scalar("SELECT COALESCE(MAX(Id), 0) FROM UserCalendarModePreferences") or 0
        with Section(cp, "A2/quick-entry"):
            self.open_view("moladmin_oren", "user")
            self.flow_quick_entry(cp, page, f"user-{self.avi}", self.w.d(3), "A2")
        with Section(cp, "A2/x-removes"):
            self.open_view("moladmin_oren", "user")
            self.flow_remove_x(cp, page, row, self.w.d(4), self.rows["R"]["assignment"], "A2")
        with Section(cp, "A2/trainee"):
            self.open_view("moladmin_oren", "user")
            self.flow_trainee(cp, page, row, self.w.d(5), self.rows["G"]["assignment"], self.trainee, "A2")

    def a3(self):
        cp = self.problems["A3"]
        i = self.ids
        en = {k: resx(k, "en-US") for k in ("Shift", "Assignee", "Date", "Time", "Note", "Hakam")}
        with Section(cp, "A3/chores-page"):
            html, grid = self.open_view("moladmin_oren", "chores", tag="on/oren/chores")
            page = self.page("moladmin_oren")
            row = self.row()
            check(cp, grid["enabled"] and grid["scope"] == f"chores:{i.mol}", f"A3: chores grid scope {grid['scope']!r} enabled {grid['enabled']}")
            date = self.w.d(2)
            chips = self.chips(page, row, date)
            commit = next((c for c in chips if c["commitment"]), None)
            if check(cp, commit is not None, f"A3 commitment: no commitment chip in Dana's d+2 cell (chips {[c['text'] for c in chips]})"):
                check(cp, commit["text"] == "Morning Shift" and commit["sub"] is not None and commit["sub"].startswith("08:00"), f"A3 commitment: name {commit['text']!r}, times {commit['sub']!r}")
                check(cp, commit["title"] == f"{commit['text']} {commit['sub']}", f"A3 commitment: tooltip {commit['title']!r}")
                check(cp, not commit["remove"] and commit["assignmentId"] == "0", f"A3 commitment: remove {commit['remove']} id {commit['assignmentId']!r}")
                check(cp, commit["detailsType"] == "shift" and commit["detailsId"] is None, f"A3 commitment: details {commit['detailsType']!r} / {commit['detailsId']!r}")
                self.shot(page, "A3_commitment_chip_en")
                ui.reveal_row(page, row)
                page.locator(ui.cell_selector(row, date)).screenshot(path=os.path.join(common.evid_dir(), "evt02_A3_commitment_cell.png"))
                self.chores_click(cp, page, "commitment", row, date, commit["i"], "shift",
                                  lambda it, ui_item: it.get("id") == self.rows["F"]["assignment"] and it.get("note") == self.f_note and ui_item["facts"].get(en["Date"]) == date)
            live = next((c for c in chips if c["assignmentId"] == str(self.rows["pot"]["chore"])), None)
            check(cp, live is not None and live["detailsType"] == "chore" and live["detailsId"] == str(self.rows["pot"]["chore"]) and live["text"] == "Kitchen",
                  f"A3 live chore: chip {live}")
        with Section(cp, "A3/home-chip"):
            page = self.page("moladmin_oren")
            row, date = self.row(), self.w.d(6)
            home = next((c for c in self.chips(page, row, date) if "chip-home" in (c["cls"] or "")), None)
            if check(cp, home is not None, f"A3 HOME: no HOME chip in Dana's d+6 cell (chips {self.cell_texts(page, date)})"):
                check(cp, not home["remove"] and home["detailsType"] == "shift" and home["detailsId"] is None, f"A3 HOME: remove {home['remove']}, details {home['detailsType']!r} / {home['detailsId']!r}")
                self.chores_click(cp, page, "HOME", row, date, home["i"], "shift", lambda it, ui_item: it.get("id") == self.rows["H"]["assignment"])
        with Section(cp, "A3/duty-chip"):
            page = self.page("moladmin_oren")
            row, date = self.row(), self.w.d(3)
            duty = next((c for c in self.chips(page, row, date) if c["detailsType"] == "duty"), None)
            if check(cp, duty is not None and not duty["remove"] and duty["assignmentId"] == "0", f"A3 duty: chip {duty}"):
                self.chores_click(cp, page, "duty", row, date, duty["i"], "duty", lambda it, ui_item: it.get("note") == self.duty_note)
        with Section(cp, "A3/other-molecule"):
            page = self.page("moladmin_oren")
            html = page.evaluate(GRID_HTML_JS) or ""
            check(cp, "Vault" not in html and self.titles["vault"] not in html and self.label not in html,
                  "A3: the molecule-2 chore, its type or a chore note is in the Chores grid")
            vault_chips = [c for c in self.chips(page, self.row(), self.w.d(1))]
            check(cp, len(vault_chips) == 1 and vault_chips[0]["text"] == "Kitchen", f"A3: Dana's d+1 Chores cell is {[c['text'] for c in vault_chips]}, expected one 'Kitchen' chip (molecule 1)")

    def chores_click(self, cp, page, label, row, date, index, want_type, check_item):
        scope = f"chores:{self.ids.mol}"
        self.mark_opener(page, row, date, index)
        try:
            got = self.open_details(page, row, date, index)
        except Exception as ex:  # noqa: BLE001 - a click that opens nothing is the finding
            cp.append(f"A3 {label}: a click on the chip sent no details request / opened no popover ({type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]})")
            return
        check(cp, f"type={want_type}&scope={scope.replace(':', '%3A')}&user={self.dana}&date={date}" in got["url"].replace("%3a", "%3A"), f"A3 {label}: request {got['url']!r}")
        items = (got["json"] or {}).get("items") or []
        ui_item = ((got["pop"] or {}).get("items") or [None])[0]
        if check(cp, got["status"] == 200 and len(items) >= 1 and ui_item is not None, f"A3 {label}: HTTP {got['status']}, {len(items)} item(s), popover item {ui_item is not None}"):
            check(cp, check_item(items[0], ui_item), f"A3 {label}: the item is not the expected one: {items[0]}")
            check(cp, not (got["pop"]["inputs"] or len(got["pop"]["buttons"]) != 1), f"A3 {label}: the popover is not read-only")
        self.shot(page, f"A3_{label}_popover_en")
        page.keyboard.press("Escape")

    def a3_rtl_and_theme(self):
        cp = self.problems["A3"]
        he = {k: resx(k, "he-IL") for k in ("AssignmentDetails_Dialog", "Chore", "Assignee", "Note", "Close")}
        with Section(cp, "A3/rtl"):
            html, grid = self.open_view("kabar_hir", "user", tag="on/kabar_hir/user")
            page = self.page("kabar_hir")
            if check(cp, grid["dir"] == "rtl" and grid["lang"].startswith("he"), f"A3 RTL: lang={grid['lang']!r} dir={grid['dir']!r}"):
                for key, day, text in [e for e in self.expectations(True) if e[0] in ("night", "heb")]:
                    chip = self.badge(page, self.w.d(day), text, kind=None)
                    check(cp, chip is not None and chip["title"] == text and chip["detailsType"] == "chore", f"A3 RTL {key}: badge {chip}")
                date, text = self.w.d(1), f"Kitchen{SEP}Night cleanup"
                chip = self.badge(page, date, text, kind=None)
                if chip:
                    got = self.open_details(page, self.row(), date, chip["i"])
                    pop = got["pop"]
                    ui_item = ((pop or {}).get("items") or [None])[0]
                    if check(cp, ui_item is not None, "A3 RTL: no popover item"):
                        check(cp, pop["label"] == he["AssignmentDetails_Dialog"] and pop["closeLabel"] == he["Close"] and ui_item["noteLabel"] == he["Note"] and he["Assignee"] in ui_item["facts"],
                              f"A3 RTL: strings {pop['label']!r} / {pop['closeLabel']!r} / {ui_item['noteLabel']!r} / {list(ui_item['facts'])}")
                        chip_rect = page.evaluate("""([sel, i]) => { const r = document.querySelectorAll(sel)[i].getBoundingClientRect(); return { left: r.left, right: r.right }; }""",
                                                  [ui.cell_selector(self.row(), date) + " .excel-calendar__assignment", chip["i"]])
                        r, vp = pop["rect"], pop["viewport"]
                        check(cp, r["left"] >= 0 and r["right"] <= vp["w"], f"A3 RTL: the popover leaves the viewport {r} {vp}")
                        clamped = not (chip_rect["right"] - r["width"] >= 8 and chip_rect["right"] <= vp["w"] - 8)
                        self.record_placement("night badge", True, chip_rect, r, vp["w"], clamped)       # whether the alignment check below ran is evidence too (review M-6)
                        if not clamped:
                            check(cp, abs(r["right"] - chip_rect["right"]) <= 2, f"A3 RTL: popover right edge {r['right']:.1f} vs chip right edge {chip_rect['right']:.1f}")
                    self.shot(page, "A3_night_popover_he")
                    self.escape_focus_check(cp, "A3 RTL night badge", page, self.row(), date, chip["i"])
                # EVT-02 review M-2: a narrow English badge on the RTL page loses its HEAD to the ellipsis ("...t cleanup"); a Hebrew badge does not.  Measured, recorded as a finding.
                clip = {}
                for key, day, text in [e for e in self.expectations(True) if e[0] in ("night", "heb")]:
                    ui.reveal_row(page, self.row())
                    clip[key] = page.evaluate(CLIP_JS, [self.row(), self.w.d(day), text])
                self.evidence["observations"].append({"rtlBadgeClip": clip})
                night = clip.get("night")
                if check(cp, night is not None, "A3 RTL clip: the night badge could not be measured"):
                    if night["overflowing"] and night["headCut"]:
                        heb = clip.get("heb") or {}
                        self.evidence["findings"].append({"id": "RTL-BADGE-HEAD-CLIP", "where": "Shifts By Person, he-IL RTL page, the badge \"Kitchen . Night cleanup\"",
                                                          "what": "an English badge that does not fit its column loses the HEAD of its text on the RTL page (the visible part reads \"...t cleanup\"): the LTR run is right-aligned and "
                                                                  "overflows to the left, so the first characters are outside the box.  The full name is in the tooltip and the details.  Cosmetic (CSS / product), not an "
                                                                  f"EVT-02 failure.  For comparison the Hebrew badge is longer than its box too (overflowing {heb.get('overflowing')}), but its head is "
                                                                  f"{'cut' if heb.get('headCut') else 'visible'} and its tail is {'cut' if heb.get('tailCut') else 'visible'} (the normal ellipsis at the end of an RTL run).",
                                                          "measure": night, "comparison": heb})
                    else:
                        self.evidence["observations"].append({"rtlBadgeHeadClip": "not reproduced: " + json.dumps(night)})
        with Section(cp, "A3/themes"):
            page = self.page("moladmin_oren")
            self.open_view("moladmin_oren", "user")
            targets = [("By Person night badge", self.row(), self.w.d(1), f"Kitchen{SEP}Night cleanup"), ("By Person Hebrew badge", self.row(), self.w.d(4), f"{HEB_TYPE}{SEP}{HEB_TITLE}"),
                       ("By Person untyped badge", self.row(), self.w.d(5), RAW_TITLE)]
            ratios = {}
            for theme in ("light", "dark"):
                for label, row, date, text in targets:
                    ui.reveal_row(page, row)
                    res = page.evaluate(CONTRAST_JS, [row, date, text, theme])
                    ratios[f"{label} / {theme}"] = res
                    if check(cp, res is not None and res["ratio"] is not None, f"A3 contrast {label} ({theme}): not measurable ({res})"):
                        check(cp, res["ratio"] >= 4.5, f"A3 contrast {label} ({theme}): {res['ratio']}:1 (text {res['fg']} on {res['bg']}), expected >= 4.5")
            self.open_view("moladmin_oren", "chores")
            for theme in ("light", "dark"):
                res = page.evaluate(CONTRAST_JS, [self.row(), self.w.d(2), "Morning Shift", theme])
                ratios[f"Chores commitment chip / {theme}"] = res
                if check(cp, res is not None and res["ratio"] is not None, f"A3 contrast commitment chip ({theme}): not measurable ({res})"):
                    check(cp, res["ratio"] >= 4.5, f"A3 contrast commitment chip ({theme}): {res['ratio']}:1 (text {res['fg']} on {res['bg']}), expected >= 4.5")
            self.evidence["contrast"] = ratios
            dark = page.evaluate("() => { document.documentElement.setAttribute('data-theme', 'dark'); return true; }")
            self.shot(page, "A3_commitment_chip_dark")
            page.evaluate("() => document.documentElement.setAttribute('data-theme', 'light')")

    def a4(self, tag):
        """Switch OFF = today."""
        cp = self.problems["A4"]
        i = self.ids
        with Section(cp, f"A4/{tag}/by-person"):
            html, grid = self.open_view("moladmin_oren", "user", tag=f"{tag}/oren/user")
            page = self.page("moladmin_oren")
            bad = [t for t in ("data-details", "data-annotation", "calendar-assignment-details", "assignment-details") if t in html]
            check(cp, not bad and grid["detailsChips"] == 0 and not grid["enabled"] and grid["detailsObject"] == "undefined", f"A4 ({tag}) By Person: switch-on markup with the switch off: {bad} {grid}")
            for key, day, text in self.expectations(False):
                chip = self.badge(page, self.w.d(day), text, kind=None)
                if not check(cp, chip is not None, f"A4 ({tag}) {key}: no badge reading {text!r} in {self.w.d(day)} (chips {self.cell_texts(page, self.w.d(day))})"):
                    continue
                check(cp, chip["title"] is None, f"A4 ({tag}) {key}: a tooltip {chip['title']!r} with the switch off")
                check(cp, chip["detailsType"] is None and chip["detailsId"] is None and not chip["remove"], f"A4 ({tag}) {key}: details {chip['detailsType']!r}, remove {chip['remove']}")
            html_grid = page.evaluate(GRID_HTML_JS) or ""
            # today (the switch off) every chore of the people shows, the other molecule's included: its type name, nothing else
            check(cp, sorted(self.cell_texts(page, self.w.d(1))) == sorted(["Kitchen", f"{self.label}-Vault"]),
                  f"A4 ({tag}) By Person: Dana's d+1 cell holds {self.cell_texts(page, self.w.d(1))}, today it holds the molecule-1 and the molecule-2 chore by type name")
            check(cp, f"{self.label} note" not in html_grid, f"A4 ({tag}) By Person: a chore note is in the grid")
            chip = self.badge(page, self.w.d(1), "Kitchen", kind=None)
            if chip:
                mark = len(self.requests)
                self.click_body(page, self.row(), self.w.d(1), chip["i"])
                check(cp, self.never_opens(page), f"A4 ({tag}) By Person: a click on the badge opened a popover with the switch off")
                check(cp, not self.details_requests_since(mark), f"A4 ({tag}) By Person: the click sent {self.details_requests_since(mark)}")
                page.keyboard.press("Escape")
        with Section(cp, f"A4/{tag}/chores"):
            html, grid = self.open_view("moladmin_oren", "chores", tag=f"{tag}/oren/chores")
            page = self.page("moladmin_oren")
            bad = [t for t in ("data-details", "data-annotation", "calendar-assignment-details") if t in html]
            check(cp, not bad and grid["detailsChips"] == 0 and not grid["enabled"], f"A4 ({tag}) Chores: switch-on markup with the switch off: {bad} {grid}")
            commit = next((c for c in self.chips(page, self.row(), self.w.d(2)) if c["commitment"]), None)
            if check(cp, commit is not None, f"A4 ({tag}) Chores: no commitment chip"):
                check(cp, commit["text"] == "Morning Shift" and commit["sub"] and commit["title"] == f"{commit['text']} {commit['sub']}" and not commit["remove"] and commit["detailsType"] is None,
                      f"A4 ({tag}) Chores: commitment chip {commit}")
                mark = len(self.requests)
                self.click_body(page, self.row(), self.w.d(2), commit["i"])
                check(cp, self.never_opens(page) and not self.details_requests_since(mark), f"A4 ({tag}) Chores: a click on the commitment chip opened / requested details")
                page.keyboard.press("Escape")
        with Section(cp, f"A4/{tag}/endpoint"):
            page = self.page("moladmin_oren")
            ui.goto_actor_page(page, f"?Start={self.start}&Mode=user&MoleculeId={i.mol}&JobTypeId={i.jt}&Tab=0")
            for name, q in {"cell form chore": f"type=chore&scope=shifts:{i.mol}:{i.jt}&user={self.dana}&date={self.w.d(1)}",
                            "cell form duty": f"type=duty&scope=shifts:{i.mol}:{i.jt}&user={self.dana}&date={self.w.d(3)}",
                            "chores shift": f"type=shift&scope=chores:{i.mol}&user={self.dana}&date={self.w.d(2)}", "malformed": "type=bogus&scope=x"}.items():
                got = self.get(page, f"{ENDPOINT}?{q}")
                check(cp, got["status"] == 404 and got["json"] is None and not (got["ct"] or "").startswith("application/json"), f"A4 ({tag}) endpoint {name}: HTTP {got['status']} {got['ct']!r}")

    def a5(self):
        cp = self.problems["A5"]
        i = self.ids
        q_chore = f"type=chore&scope=shifts:{i.mol}:{i.jt}&user={self.dana}&date={self.w.d(1)}"
        with Section(cp, "A5/oren-probes"):
            page = self.page("moladmin_oren")
            ui.goto_actor_page(page, f"?Start={self.start}&Mode=user&MoleculeId={i.mol}&JobTypeId={i.jt}&Tab=0")
            got = self.get(page, f"{ENDPOINT}?{q_chore}")
            ids = sorted(it["id"] for it in ((got["json"] or {}).get("items") or []))
            check(cp, got["status"] == 200 and ids == [self.rows["night"]["chore"]], f"A5 cell form: HTTP {got['status']} items {ids}, expected only the molecule-1 chore {self.rows['night']['chore']}")
            check(cp, "Vault" not in got["text"] and self.titles["vault"] not in got["text"], "A5 cell form: the molecule-2 chore is in the answer")
            check(cp, self.rows["vault"]["chore"] not in ids, "A5 cell form: the molecule-2 chore id is listed")
            got = self.get(page, f"{ENDPOINT}?type=chore&scope=shifts:{i.mol}:{i.jt}&user={self.dana}&date={self.w.d(0)}")
            check(cp, got["status"] == 200 and len((got["json"] or {}).get("items") or []) == 2, f"A5 two chores: HTTP {got['status']} {got['text'][:100]!r}")
            for name, q in {"another molecule's scope": f"type=chore&scope=shifts:{i.mol2}:{i.jt}&user={self.dana}&date={self.w.d(1)}",
                            "a day without a chore": f"type=chore&scope=shifts:{i.mol}:{i.jt}&user={self.dana}&date={self.w.d(6)}",
                            "the chores scope for a duty": f"type=duty&scope=chores:{i.mol}&user={self.dana}&date={self.w.d(1)}"}.items():
                got = self.get(page, f"{ENDPOINT}?{q}")
                check(cp, got["status"] == 404, f"A5 {name}: HTTP {got['status']}, expected 404 ({got['text'][:80]!r})")
        with Section(cp, "A5/employee"):
            emp = self.page("emp_tz_alhut")
            resp = ui.goto(emp, self.url("user"), expect_ok=False)
            view_open = resp is not None and resp.status == 200 and "/AccessDenied" not in ui.path_of(emp.url) and emp.locator(".excel-calendar__cell").count() > 0
            got = self.get(emp, f"{ENDPOINT}?{q_chore}")
            self.evidence["observations"].append({"employee": {"viewOpen": view_open, "detailsStatus": got["status"]}})
            check(cp, (got["status"] == 200) == view_open, f"A5 employee: the view is {'open' if view_open else 'closed'} (HTTP {resp.status if resp else None}) but the details answer {got['status']}")
            if view_open and got["status"] == 200:
                text = f"Kitchen{SEP}Night cleanup"
                chip = self.badge(emp, self.w.d(1), text, kind=None)
                if check(cp, chip is not None and chip["detailsType"] == "chore", f"A5 employee: no clickable badge {chip}"):
                    try:
                        shown = self.open_details(emp, self.row(), self.w.d(1), chip["i"])
                        check(cp, shown["status"] == 200 and shown["pop"] and shown["pop"]["items"] and shown["pop"]["items"][0]["note"] == self.chore_notes["night"], "A5 employee: the popover is not Dana's chore details")
                        emp.keyboard.press("Escape")
                    except Exception as ex:  # noqa: BLE001
                        cp.append(f"A5 employee: the click opened no popover ({type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]})")
        with Section(cp, "A5/molecule-2-admin"):
            ella = self.page("moladmin_ella")
            resp = ui.goto(ella, f"/Calendar/Shifts?Start={self.start}&Mode=user&MoleculeId={i.mol2}&JobTypeId={i.jt}&Tab=0", expect_ok=False)
            html = ella.evaluate(GRID_HTML_JS) or ""
            check(cp, self.label not in html and "Night cleanup" not in html and "Vault" not in html and RAW_TITLE not in html, "A5 molecule-2 admin: a molecule-1 title is in his own By Person grid")
            got = self.get(ella, f"{ENDPOINT}?{q_chore}")
            check(cp, got["status"] == 404, f"A5 molecule-2 admin: molecule 1 scope answers HTTP {got['status']}, expected 404")
            got2 = self.get(ella, f"{ENDPOINT}?type=chore&scope=shifts:{i.mol2}:{i.jt}&user={self.dana}&date={self.w.d(1)}")
            check(cp, "Night cleanup" not in got2["text"] and self.titles["vault"] not in got2["text"] and "Vault" not in got2["text"], "A5 molecule-2 admin: his own scope returned a molecule-1 / molecule-2 fixture title for Dana")
            self.evidence["observations"].append({"ella": {"viewStatus": resp.status if resp else None, "ownScopeForDana": got2["status"]}})
        with Section(cp, "A5/project-2-manager"):
            self.second = make_second_tenant.ensure_second_tenant(self.ctx.browser) if self.second is None else self.second
            c2, p2 = make_second_tenant.login_manager(self.ctx.browser)
            self.ctx.track(c2)
            self.hook(p2, "bv2.manager")
            ui.goto(p2, "/My")
            same = {}
            for name, q in {"Project 1 chore": q_chore, "Project 1 duty": f"type=duty&scope=shifts:{i.mol}:{i.jt}&user={self.dana}&date={self.w.d(3)}",
                            "a nonexistent scope": f"type=chore&scope=shifts:999999:1&user={self.dana}&date={self.w.d(1)}"}.items():
                got = self.get(p2, f"{ENDPOINT}?{q}")
                same[name] = (got["status"], got["ct"], norm(got["text"]))
                check(cp, got["status"] == 404, f"A5 Project 2 manager {name}: HTTP {got['status']}, expected 404")
            check(cp, len(set(same.values())) == 1, f"A5 Project 2 manager: the answers differ: { {k: (v[0], v[1], len(v[2])) for k, v in same.items()} }")
            ui.goto(p2, "/My")
            p2.close()

    def a6(self, before, after):
        cp = self.problems["A6"]
        diff = db.diff_digests(before, after)
        check(cp, not diff, f"A6: the read-only views and clicks changed rows: {diff}")
        check(cp, not self.page_errors, f"A6: uncaught page errors: {self.page_errors[:5]}")
        check(cp, not self.dialogs, f"A6: native dialogs opened: {self.dialogs[:5]}")
        self.evidence["digestDiff"] = diff
        self.evidence["consoleErrors"] = self.console_errors[:30]


TABLES = ["Chores", "OnDuties", "ShiftAssignments", "ShiftInstances"]


def counts():
    return {t: db.count(t) for t in TABLES + ["ChoreTypes", "UserCalendarModePreferences"] if has_table(t)}


def run(ctx):
    r = Run(ctx)
    evidence = r.evidence
    r.initial_switch = r.switch_row()
    r.switch_on = bool(r.initial_switch)
    evidence["initialSwitch"] = r.initial_switch
    counts_start = counts()
    leftovers, counts_after, before, after = None, None, None, None
    try:
        with Section(r.problems["setup"], "setup/fixtures"):
            if r.initial_switch:
                r.set_switch(False)
            r.product_flow()
            r.insert_fixtures()
            r.second = make_second_tenant.ensure_second_tenant(ctx.browser)
            evidence["secondTenant"] = {k: v for k, v in r.second.items() if k in ("created", "projectId", "moleculeId")}
        if len(r.rows) != 13:
            raise AssertionError(f"only {len(r.rows)} of 13 fixtures were written: {sorted(r.rows)}; setup problems: {r.problems['setup']}")
        r.case = "A4"
        r.a4("off")                                  # the switch has never been on in this run: today
        r.set_switch(True)
        before = db.table_digests(TABLES)
        r.case = "A1"
        r.a1()
        r.case = "A2"
        r.a2()
        r.case = "A3"
        r.a3()
        r.a3_rtl_and_theme()
        r.case = "A5"
        r.a5()
        after = db.table_digests(TABLES)
        r.case = "A2"
        r.a2_writes()
        r.set_switch(False)                          # live, no restart
        r.case = "A4"
        r.a4("off2")
    finally:
        try:
            if r.initial_switch is not None and r.switch_row() != r.initial_switch:
                r.set_switch(bool(r.initial_switch))
        except Exception as ex:  # noqa: BLE001 - recorded: the run must still clean its fixtures
            evidence["observations"].append({"switchRestoreFailed": f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:200]}"})
            ctx.notes.append(f"the switch was not put back to {r.initial_switch}: {type(ex).__name__}")
        leftovers = r.remove_fixtures()
        counts_after = counts()
        evidence["cleanup"] = leftovers
        evidence["finalSwitch"] = r.switch_row()

    if before is not None and after is not None:
        r.a6(before, after)
    else:
        r.problems["A6"].append("A6: the run did not reach the end of its reads - no digest comparison")
    check(r.problems["A6"], counts_start == counts_after, f"A6: row counts moved around the run (fixtures included): {counts_start} -> {counts_after}")
    evidence["rowCounts"] = {"start": counts_start, "end": counts_after}
    r.retry_report(r.problems)
    cases = {c: {"result": "PASS" if not probs else "FAIL", "problems": probs} for c, probs in r.problems.items()}
    evidence["cases"] = cases
    problems = [p for probs in r.problems.values() for p in probs]
    if any(v for v in leftovers.values()):
        problems.append(f"cleanup left fixtures behind: {leftovers}")
    if r.switch_row() != r.initial_switch:
        problems.append(f"the switch is {r.switch_row()}, it was {r.initial_switch} when the run started")
    evidence["problems"] = problems
    ctx.save("evidence", evidence)
    ctx.save("views", evidence["views"])
    sha = (ctx.cfg.build_sha or "unknown")[:7]
    assert not problems, f"{len(problems)} problem(s) on build {sha} (cases: " + ", ".join(f"{c}={v['result']}" for c, v in cases.items()) + "):\n  - " + "\n  - ".join(problems[:80])
    return {"build": sha, "cases": {c: v["result"] for c, v in cases.items()}, "cleanup": leftovers}
