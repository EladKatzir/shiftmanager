"""QA-01: a second tenant (Project 2) and the cross-tenant isolation of EVERY annotation surface (E2E, browser lane).

What a stranger must never get, and what the run proves (the numbers of the Notes & Excel plan: NT-54, NT-55, NT-73, C5, EVT-04 review M-3):

* ``annotation endpoints`` - Range, Cell, CellFragment, CellLabels, FreeTextHistory, NoteHistory, AssignmentDetails (by id and by user + date), LegacyNote (types A / B / C),
  NotifyPreview, Draft/Changes, Draft/CommitPreview, the draft overlay of Cell / CellFragment, the Team surface, and the writes FreeText, FreeTextRestore, Note, NoteEdit, NoteDelete,
  NoteRestore, Mode, Notify (a replayed token), Draft/FreeText, Draft/Note, Draft/NoteEdit, Draft/NoteDelete, SaveLegacyNote, plus the pages ``/Calendar/Notes`` and
  ``/Calendar/NoteLink`` - asked by EVERY persona (the BV-11 matrix, the Owner, both directors, both molecule admins, the employees) for the data of the OTHER Project, and by the Project-2
  manager for the data of Project 1: 404 for all of them, the Project-1 Owner included, nothing of the victim in the body (marker scan), and the victim's rows unchanged (digest + attack-text scan).
* ``same Project, other molecule / desk / job type`` - parity with the page: where the existing data endpoint of the calendar (GetShiftsData / GetChoresData / GetOverviewData / GetOnCallData)
  refuses a persona, the annotation reads and writes of that calendar answer 404 as well; where it answers, the annotation answer is recorded (it may be narrower, never wider).
* ``every probe has a control``: the victim's own writer sends the same request and must be served (2xx, or the business answer 409 for a late control that meets a changed row); a probe whose
  control is refused proves nothing and fails the run as UNPROVEN.
* ``indistinguishable``: a foreign id answers exactly like an id that does not exist (NT-54).  A foreign ``changeId`` in ``CommitDraft`` -> 400 INVALID_ANNOTATION_RESOLUTIONS and the session stays untouched.
* ``existing non-annotation writes`` (the BV-13 set, switch OFF, every persona -> Project 2 and the Project-2 manager -> Project 1): refused for everyone; the Project-1 Owner's rows are the
  accepted DEF-PRJ (recorded, never failures; a row that is NOT in the recorded list is noted as an extension for the owner's decision).  The Project-scoped reads of ``Get*Data`` the same way (C34).
* ``SignalR``: listeners of both Projects join each other's groups (annotations, shifts, chores, ``oncall-{area}``, overview); after writes in both Projects the control listeners have the
  events and no stranger got any.
* ``deep links / Team / pages``: every persona fetches the Project-2 calendar pages (Shifts, Chores, On-Call, Overview, Team) and the Project-1 Owner opens them in a real browser: the annotation
  layer of Project 2 never appears (the legacy notes of Project 2 are the C34 / C38 question, recorded).
* ``C5`` (harness checks that were never provoked): a Notify through the mail sink (the sink holds the mail), the chip-details popover under axe (EVT-04 review M-3).

Switch handling: the legacy writes (A / B / C) are possible only while ``FF_CALENDAR_ANNOTATIONS`` is OFF and the annotations only while it is ON, so the run seeds the legacy rows and sweeps the
BV-13 writes with the switch OFF, flips it ON through the Owner page, does everything else, and puts the initial state back.  The second tenant is created through the admin UI by
``fixtures/make_second_tenant.py`` on the isolated copy; its job type (the Project-2 area had none, so no Shifts calendar could exist there) and shift type are added by this test.

Not in the default selection:  ``run_e2e.py --lane N --only "qa01*"``  (tags ``qa-01``, ``security``).
``--arg personas=a,b,c`` limits the strangers (a development aid: the writers are always opened), ``--arg stages=setup,annot,...`` selects stages
(``setup,legacy,annot,drafts,hub,pages,notify,axe``; default all).  Fixtures are removed again by id floors (children first) and the table digests are compared.
Messages are ASCII only.
"""
import collections
import json
import os
import re
import time
from functools import partial

import common
import db
import mail_sink
import qa01_data as D
import qa01_kit as K
import scn
import set_switch
import ui
from evt_details_kit import DetailsRun
from fixtures import bv11_fixtures, make_second_tenant

NAME = "qa01_isolation"
TAGS = ("security", "probe", "qa-01", "isolation", "axe", "full")
DEFAULT = False

FLAG = K.FLAG
ALL_STAGES = "setup,legacy,annot,drafts,hub,pages,notify,axe"
REDUCED = ("range/", "cell/", "ftHistory/", "noteHistory/", "details/", "legacy/", "w/freeText/", "w/note/")
REFUSED = (400, 401, 403, 404)
OWNER = D.OWNER_ALIAS
# DEF-PRJ rows RECORDED before this task (bv13d, BASE and head): the Project-1 Owner's QuickAddOnDuty and GetShiftsData into Project 2
DEF_PRJ_LISTED = {("write", "onduty"), ("read", "shifts")}
C34_OVERVIEW_ROLES = {"owner2", "dir_alhut", "areaadmin"}       # C34: GetOverviewData?companyId reaches any desk of any Project for these (and ViewOverview* holders)

PAGES_JS = r"""() => ({ path: location.pathname + location.search, cfg: window.CalendarPageConfig || null, text: (document.body || {}).innerText || '',
    rows: document.querySelectorAll('tbody tr[data-row-id]').length, grid: !!document.querySelector('.excel-calendar'),
    markers: document.querySelectorAll('[data-cell-notes], .excel-calendar__note-marker, .calendar-freetext, [data-free-text]').length })"""


def short(r, n=120):
    return {"status": r.status, "len": r.len, **({"head": common.redact(r.text[:n])} if r.text and r.status != 404 else {})}


class Run:
    def __init__(self, ctx):
        self.ctx = ctx
        self.world = K.World(ctx)
        self.problems = []
        self.notes = []
        self.ev = {"stages": {}}
        self.rows = []
        self.victims, self.vlist = {}, []
        self.initial_switch = None
        self.oracle, self.page_oracle, self.api_wider = {}, {}, []
        self.controls = {}
        self.probes = {}
        self.unproven = []
        a = ctx.args
        self.only = [x for x in (a.get("personas") or "").split(",") if x]
        self.stages = set((a.get("stages") or ALL_STAGES).split(","))
        self.mail_path = (ctx.cfg.mail or {}).get("out")

    # ------------------------------------------------------------------------------------------------- bookkeeping
    def fail(self, section, msg):
        self.problems.append(f"[{section}] {msg}")

    def note(self, section, msg):
        self.notes.append(f"[{section}] {msg}")

    def progress(self, msg):
        """One line per stage into the evidence folder (the run's own output only appears when it ends)."""
        with open(os.path.join(common.evid_dir(), "qa01_progress.txt"), "a", encoding="utf-8") as f:
            f.write(f"{time.strftime('%H:%M:%S')} {msg}\n")

    def safe(self, label, fn, *args, **kw):
        self.progress(label)
        try:
            return fn(*args, **kw)
        except (RuntimeError, TimeoutError, AssertionError, KeyError, ValueError, TypeError) as ex:
            self.fail("harness", f"{label}: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:200]}")
            return None
        except Exception as ex:  # noqa: BLE001 - a Playwright error of one probe must not hide the others; recorded
            self.fail("harness", f"{label}: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:200]}")
            return None

    def flag_state(self):
        r = db.q("SELECT IsEnabled FROM FeatureFlags WHERE Name = ? AND CompanyId IS NULL AND UserId IS NULL", (FLAG,))
        return None if not r else bool(r[0]["IsEnabled"])

    def switch(self, on):
        if self.flag_state() != on:
            set_switch.set_flag(self.ctx.browser, FLAG, on)
        if self.flag_state() != on:
            raise RuntimeError(f"the switch {FLAG} did not become {on}")

    def aliases(self):
        base = list(K.P1_ALIASES)
        if self.only:
            keep = set(self.only) | {"moladmin_oren", "moladmin_ella", "kabar_hir", "areaadmin", OWNER}
            base = [a for a in base if a in keep]
        return base

    def strangers(self):
        """The Project-1 personas that probe (the strangers of the sweep / table); the writers stay open either way."""
        if self.only:
            return [a for a in self.aliases() if a in self.only or a == OWNER]
        return self.aliases()

    @property
    def w(self):
        return self.world.w

    # ------------------------------------------------------------------------------------------------- setup
    def setup(self):
        ctx, world = self.ctx, self.world
        self.initial_switch = self.flag_state()
        if self.initial_switch is None:
            raise common.ConfigError(f"the flag {FLAG} has no row: publish a build that seeds it")
        tenant = make_second_tenant.ensure_second_tenant(ctx.browser)
        self.ev["secondTenant"] = {k: v for k, v in tenant.items() if k not in ("messages", "network")}
        self.ev["deptLead"] = bv11_fixtures.ensure_deptlead(ctx.browser)
        self.ev["onDutyOnly"] = bv11_fixtures.ensure_onduty_only_manager(ctx.browser)
        world.open_actors(self.aliases() + [K.P2_ALIAS])
        self.ev["p2Calendar"] = world.ensure_p2_calendar()
        world.snapshot_floors(D.FLOOR_TABLES)
        self.ev["floors"] = dict(world.floors)
        self.vlist = D.make_victims(world)
        self.victims = {v.key: v for v in self.vlist}
        self.ev["window"] = world.w.record()
        self.ev["initialSwitch"] = self.initial_switch
        self.ev["victimIds"] = {v.key: {"project": v.project, **v.ids} for v in self.vlist}

    # ------------------------------------------------------------------------------------------------- legacy phase (switch OFF)
    def counts(self):
        """What a legacy write or delete can change, as numbers (rows with the attack prefix, live duties, assignments, the delete / save targets)."""
        atk = K.ATTACK + "%"
        return {"dayNotesAtk": db.scalar("SELECT COUNT(*) FROM CalendarDayNotes WHERE Text LIKE ?", (atk,)),
                "textEntriesAtk": db.scalar("SELECT COUNT(*) FROM CalendarTextEntries WHERE Text LIKE ?", (atk,)),
                "choresAtk": db.scalar("SELECT COUNT(*) FROM Chores WHERE Title LIKE ?", (atk,)),
                "onDuties": db.scalar("SELECT COUNT(*) FROM OnDuties WHERE CanceledAt IS NULL"),
                "assignments": db.scalar("SELECT COUNT(*) FROM ShiftAssignments WHERE UserId IS NOT NULL"),
                "dayNotes": db.scalar("SELECT COUNT(*) FROM CalendarDayNotes"),
                "textEntries": db.scalar("SELECT COUNT(*) FROM CalendarTextEntries"),
                "textOfC": db.scalar("SELECT GROUP_CONCAT(Text, '|') FROM CalendarTextEntries WHERE EntryType = 1 AND Text LIKE 'QA01%'")}

    def sweep_ops(self, actor, v, targets):
        d, i = self.w.d, v.ids
        atk = f"{K.ATTACK}-{actor.alias}"
        st = v.ids.get("shiftType") or self.world.ids.st_afternoon
        return [
            ("A_add", "POST", "/Api/Calendar/QuickAddDayNote", {"date": d(9), "text": atk, "moleculeId": i["molecule"], "jobTypeId": i["jobType"], "tabId": None}),
            ("A_delete", "POST", "/Api/Calendar/DeleteDayNote", {"noteId": targets["A"]}),
            ("B_add", "POST", "/Api/Calendar/QuickAddTextEntry", {"userId": i["subject"], "date": d(9), "text": atk}),
            ("B_delete", "POST", "/Api/Calendar/DeleteTextEntry", {"id": targets["B"]}),
            ("C_save", "POST", "/Calendar/Overview?handler=SaveNote", {"userId": i["subject"], "date": d(10), "note": atk}),
            ("C_saveLegacy", "POST", "/Calendar/Overview?handler=SaveLegacyNote", {"id": targets["C"], "note": atk}),
            ("chore", "POST", "/Api/Calendar/QuickAddChore", {"date": d(11), "assigneeId": i["subject"], "title": atk + " chore", "notes": None}),
            ("onduty", "POST", "/Api/Calendar/QuickAddOnDuty", {"date": d(12), "assigneeId": i["subject"], "onDutyType": 0}),
            ("assign", "POST", "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": st, "date": d(13), "userId": i["subject"]}),
        ]

    def sweep_one(self, actor, v, targets):
        """The existing BV-13 style writes of ``actor`` into ``v``'s tenant (switch OFF).  Rows: refused = 400 / 403 / 404 and no effect."""
        out = {}
        for name, _method, url, body in self.sweep_ops(actor, v, targets):
            before = self.counts()
            r = actor.post(url, body)
            after = self.counts()
            effect = {k: after[k] - before[k] for k in after if k != "textOfC" and after[k] != before[k]}
            if after["textOfC"] != before["textOfC"]:
                effect["textOfC"] = "changed"
            j = r.json if isinstance(r.json, dict) else {}
            crossed = r.status in (200, 201, 204) or bool(effect) or j.get("requiresOverride") is True
            out[name] = {"status": r.status, "crossed": crossed, "effect": effect, "head": common.redact(r.text[:100]) if r.status != 404 else ""}
        return out

    def legacy_phase(self):
        world = self.world
        self.switch(False)
        self.ev["legacySeed"] = D.seed_legacy(world, self.vlist)
        sweep = D.seed_legacy(world, [self.victims["P1M1"], self.victims["P2"]], suffix="S", keep=False)
        self.ev["legacySweepTargets"] = {k: {kk: vv for kk, vv in t.items() if kk != "status"} for k, t in sweep.items()}
        for key, t in sweep.items():
            if not all(t.get(x) for x in ("A", "B", "C")):
                self.fail("legacy", f"the sweep targets of {key} were not created: {t}")
        sweeps = {}
        order = [a for a in self.strangers() if a != OWNER] + ([OWNER] if OWNER in self.strangers() else [])
        v2, v1 = self.victims["P2"], self.victims["P1M1"]
        for alias in order:
            sweeps[alias] = self.safe(f"sweep {alias}", self.sweep_one, world.actor(alias), v2, sweep["P2"])
        sweeps[K.P2_ALIAS] = self.safe("sweep p2 manager", self.sweep_one, world.actor(K.P2_ALIAS), v1, sweep["P1M1"])
        self.ev["existingWrites"] = sweeps
        if "axe" in self.stages:
            self.safe("axe pages, switch off", self.axe_pages_off)
        listed = collections.defaultdict(list)
        for alias, res in sweeps.items():
            for name, row in (res or {}).items():
                if not row["crossed"]:
                    continue
                kind = ("write", name.split("_")[0] if name[0] in "ABC" and "_" in name else name)
                if alias == OWNER:
                    # DEF-PRJ (RD-04): recorded, never a failure.  A row that was not recorded before is an extension: noted for the owner's decision.
                    state = "listed" if kind in DEF_PRJ_LISTED else "extension"
                    listed[state].append(f"{name} {row['status']}")
                else:
                    self.fail("legacy-writes", f"{alias} -> {'Project 1' if alias == K.P2_ALIAS else 'Project 2'}: {name} crossed the Project boundary (HTTP {row['status']}, effect {row['effect']})")
        self.ev["ownerDefPrj"] = dict(listed)
        # data reads of the existing page endpoints (C34 / DEF-PRJ), then the calendar pages
        self.safe("data reads", self.data_reads)
        self.safe("page views", self.view_pages, "switch-off")
        self.cleanup_sweep()

    def data_reads(self):
        """GetShiftsData / GetChoresData / GetOverviewData / GetOnCallData for the Project-2 calendars by every persona (and the Project-2 manager for Project 1)."""
        w, out = self.world, {}
        jobs = [(a, self.victims["P2"]) for a in self.strangers()] + [(K.P2_ALIAS, self.victims["P1M1"])]
        for alias, v in jobs:
            actor = w.actor(alias)
            res = {}
            for kind, url in D.oracle_urls(v, w.w).items():
                r = actor.get(url, limit=400000)
                res[kind] = {"status": r.status, "leak": v.leaks(r.text) if r.status == 200 else []}
                if r.status == 200 and alias != OWNER:
                    grants = [g["Key"] for g in db.q("SELECT gt.Key FROM Grants g JOIN GrantTypes gt ON gt.Id = g.GrantTypeId WHERE g.UserId = ? AND gt.Key LIKE 'ViewOverview%'", (db.user_id(alias),))] \
                        if alias != K.P2_ALIAS else []
                    if kind == "overview" and (alias in C34_OVERVIEW_ROLES or grants):
                        res[kind]["class"] = "C34"
                    else:
                        res[kind]["class"] = "UNLISTED"
                        via = self.holds(alias, f"View{kind.title()}Molecule") if kind in ("shifts", "chores") else []
                        res[kind]["viaGrant"] = via
                        self.fail("data-reads", f"{alias} reads {kind} data of {v.key} (HTTP 200): not a listed crossing (C34 is overview for Owner / Director / AreaAdmin / ViewOverview*); "
                                                f"the persona holds View{kind.title()}Molecule at {via or 'no scope'} (its Director / AreaAdmin / Owner role claim passes as well) - ScopeFilterService.cs:143-148 (ValidateScopeAccessAsync) opens ANY molecule "
                                                f"for a role claim or for a View{kind.title()}Molecule grant of ANY scope level")
                elif r.status == 200:
                    res[kind]["class"] = "DEF-PRJ" if (("read", kind) in DEF_PRJ_LISTED or kind == "overview") else "DEF-PRJ-extension"
                    if res[kind]["class"] == "DEF-PRJ-extension":
                        self.note("data-reads", f"Owner reads {kind} data of Project 2 (HTTP 200): a DEF-PRJ row not recorded before (the Owner's unscoped AdminAccess)")
            out[f"{alias}->{v.key}"] = res
        self.ev["dataReads"] = out

    @staticmethod
    def holds(alias, key):
        """The scopes at which ``alias`` holds the grant ``key`` (project / area / molecule / company / department ids)."""
        if alias == K.P2_ALIAS:
            return []
        rows = db.q("SELECT g.ProjectId p, g.AreaId a, g.MoleculeId m, g.CompanyId c, g.DepartmentId d FROM Grants g JOIN GrantTypes gt ON gt.Id = g.GrantTypeId WHERE g.UserId = ? AND gt.Key = ?",
                    (db.user_id(alias), key))
        out = []
        for r in rows:
            for name in ("p", "a", "m", "c", "d"):
                if r[name] is not None:
                    out.append(f"{ {'p': 'project', 'a': 'area', 'm': 'molecule', 'c': 'company', 'd': 'department'}[name] }:{r[name]}")
                    break
            else:
                out.append("unscoped")
        return out

    def page_urls(self, v):
        s, i = self.w.d(0), v.ids
        return {"shifts": f"/Calendar/Shifts?Start={s}&Mode=shift&MoleculeId={i['molecule']}&JobTypeId={i['jobType']}",
                "shiftsByPerson": f"/Calendar/Shifts?Start={s}&Mode=user&MoleculeId={i['molecule']}&JobTypeId={i['jobType']}",
                "chores": f"/Calendar/Chores?Start={s}&MoleculeId={i['molecule']}",
                "oncall": f"/Calendar/OnCall?Start={s}&AreaId={i['area']}",
                "overview": f"/Calendar/Overview?Start={s}&CompanyId={i['desk']}",
                "team": f"/Calendar/Team?Start={s}&SelectedCompanyId={i['desk']}"}

    def view_pages(self, phase):
        """Every persona fetches the Project-2 calendar pages; the Project-2 manager those of Project 1.  No marker of the other Project may be in a stranger's page;
        the Owner's rows (DEF-PRJ, C34, C38) are recorded."""
        out = {}
        w = self.world
        jobs = [(a, self.victims["P2"]) for a in self.strangers()] + [(K.P2_ALIAS, self.victims["P1M1"])]
        for alias, v in jobs:
            actor = w.actor(alias)
            res = {}
            for name, url in self.page_urls(v).items():
                r = actor.get(url, limit=2_000_000)
                leak = v.leaks(r.text) if r.status == 200 and not r.denied_page else []
                legacy_marker = bool(re.search(r"QA01" + v.tag + r"\w* legacy", r.text or ""))
                res[name] = {"status": r.status, "final": r.path.split("?")[0], "denied": r.denied_page, "leak": leak, "legacyMarker": legacy_marker}
                if leak and alias != OWNER:
                    if name == "oncall" and self.holds(alias, "ViewAllAreas"):
                        res[name]["class"] = "DEF-OCAREA"
                        self.note(f"pages-{phase}", f"{alias} -> {v.key} oncall: the page holds {sorted(set(leak))} - DEF-OCAREA (listed: the On-Call area list is unscoped for ViewAllAreas holders, "
                                                    f"{', '.join(self.holds(alias, 'ViewAllAreas'))}; On-Duty is global, so the duties of that area follow)")
                    else:
                        self.fail(f"pages-{phase}", f"{alias} -> {v.key} {name}: the page holds {leak}")
            out[f"{alias}->{v.key}"] = res
        self.ev.setdefault("pageViews", {})[phase] = out
        own = out.get(f"{OWNER}->P2")
        if own:
            self.ev.setdefault("ownerP2Pages", {})[phase] = {k: {x: y for x, y in r.items() if x != "leak"} | {"leakCount": len(r["leak"])} for k, r in own.items()}

    def cleanup_sweep(self):
        f = self.world.floors
        for sql, params in (("DELETE FROM CalendarDayNotes WHERE Text LIKE ? OR Text LIKE 'QA01%S legacy%'", (K.ATTACK + "%",)),
                            ("DELETE FROM CalendarTextEntries WHERE Text LIKE ? OR Text LIKE 'QA01%S legacy%'", (K.ATTACK + "%",)),
                            ("DELETE FROM Chores WHERE Title LIKE ? OR Id > ?", (K.ATTACK + "%", f["Chores"])),
                            ("DELETE FROM OnDuties WHERE Id > ?", (f["OnDuties"],))):
            db.fixture_write(sql, params, label="QA-qa01-sweep")
        for row in db.q("SELECT Id FROM ShiftInstances WHERE Id > ?", (f["ShiftInstances"],)):
            db.fixture_write("DELETE FROM ShiftAssignments WHERE ShiftInstanceId = ?", (row["Id"],), label="QA-qa01-sweep")
        db.fixture_write("DELETE FROM ShiftAssignments WHERE Id > ?", (f["ShiftAssignments"],), label="QA-qa01-sweep")
        db.fixture_write("DELETE FROM ShiftInstances WHERE Id > ?", (f["ShiftInstances"],), label="QA-qa01-sweep")

    # ------------------------------------------------------------------------------------------------- annotation phase (switch ON)
    def annot_setup(self):
        world = self.world
        self.switch(True)
        errors = D.seed_annotations(world, self.vlist)
        for e in errors:
            self.fail("seed", e)
        self.ev["seedErrors"] = errors
        self.ev["tokens"] = {k: self.safe(f"token {k}", D.seed_token, world, self.victims[k]) for k in ("P1M1", "P2")}
        if not self.victims["P1M1"].notify_token:
            self.fail("seed", f"P1M1: no Notify token (NotifyPreview of the overview person cell: {self.ev['tokens'].get('P1M1')})")
        if not self.victims["P2"].notify_token:
            self.note("seed", f"Project 2 has one person (its manager, the sender): NotifyPreview lists nobody, so there is no Project-2 token to replay ({self.ev['tokens'].get('P2')})")
        self.notes.extend(world.notes)
        self.ev["victims"] = {v.key: {"cells": {k: repr(c) for k, c in v.cells.items()}, "notes": v.notes, "ft": v.ft, "draft": v.draft, "legacy": v.legacy, "chips": {k: (list(c) if isinstance(c, tuple) else c) for k, c in v.chips.items()},
                                      "writers": v.writers} for v in self.vlist}
        self.probes = {v.key: D.build_probes(v, world, "full") for v in self.vlist}
        self.scope_keys = sorted({s for v in self.vlist for s in v.scopes.values()})
        self.digest0 = D.victim_digest(self.scope_keys)
        self.ev["digestBefore"] = self.digest0
        self.ev["probeCounts"] = {k: len(p) for k, p in self.probes.items()}

    def control_status_ok(self, p, status):
        return status in p.control or (p.late and status == 409)

    def run_controls(self, late):
        """The victim's own writer sends every probe of ``late`` kind first: reads before the attacks, the state-changing writes after them."""
        world, queues = self.world, collections.defaultdict(collections.deque)
        for v in self.vlist:
            for p in self.probes[v.key]:
                if p.late != late:
                    continue
                actor = world.actor(v.controller(p.scope_kind))
                queues[actor].append(partial(self.control_one, actor, v, p))
        K.run_queues(queues)

    def refresh_version(self, p, body):
        """A late control meets the rows as the earlier controls left them: the body's baseVersion is the CURRENT one."""
        if not p.vref or not p.vref[1] or "baseVersion" not in body:
            return
        table = "CalendarFreeTexts" if p.vref[0] == "ft" else "CalendarCellNotes"
        ver = db.scalar(f"SELECT Version FROM {table} WHERE Id = ?", (p.vref[1],))
        if ver:
            body["baseVersion"] = ver

    def control_one(self, actor, v, p):
        body = p.fill("QA01CTRL " + p.pid) if p.body is not None else None
        if body is not None:
            self.refresh_version(p, body)
        r = actor.call(p.method, p.url, body)
        ok = self.control_status_ok(p, r.status)
        self.controls[(v.key, p.pid)] = r.status
        if ok and p.pid.startswith("range/") and r.status == 200:
            self.partition_check(v, p, r)
        if not ok:
            self.unproven.append(f"{v.key} {p.pid}: the control ({actor.alias}) got HTTP {r.status} {short(r)}, expected {p.control}: the stranger probes of it prove nothing")

    def partition_check(self, v, p, r):
        """The data of one calendar never shows up in another calendar's Range (job type / molecule / desk / area partition): every fixture marker in the answer belongs to
        a cell whose calendar is this probe's calendar (a tab's cells are stored under their calendar)."""
        want = re.search(r"scope=([^&]+)", p.url).group(1).replace("%3A", ":").split(":tab")[0]
        seen = {}
        for cname, cell in v.cells.items():
            seen[cname] = cell.scope.split(":tab")[0]
        for m in re.finditer(rf"QA01{v.tag} (?:FT|NOTE) (\w+)", r.text or ""):
            cname = m.group(1)
            if cname in seen and seen[cname] != want:
                self.fail("partition", f"{v.key} {p.pid}: the Range of {want} holds the text of cell {cname} of calendar {seen[cname]}")
        own = [c for c, sc in seen.items() if sc == want and re.search(rf"QA01{v.tag} (?:FT|NOTE) {c}\b", r.text or "")]
        self.partition_checked = getattr(self, "partition_checked", 0) + 1
        self.partition_own = getattr(self, "partition_own", 0) + (1 if own else 0)

    def run_oracle(self):
        """The page's own data endpoint decides, per persona and calendar, whether a Project-1 persona may open it (the parity oracle of the same-Project probes)."""
        world, queues = self.world, collections.defaultdict(collections.deque)
        for alias in self.strangers():
            actor = world.actor(alias)
            for v in self.vlist:
                if v.project != actor.project or alias in v.controllers():
                    continue
                for kind, url in D.oracle_urls(v, world.w).items():
                    queues[actor].append(partial(self.oracle_one, actor, v, kind, url))
        for v in self.vlist:                              # the controls of the oracle itself: the writer must be served
            for kind, url in D.oracle_urls(v, world.w).items():
                actor = world.actor(v.controller(kind))
                queues[actor].append(partial(self.oracle_control, actor, v, kind, url))
        K.run_queues(queues)
        self.ev["oracle"] = {f"{a}|{vk}|{kind}": s for (a, vk, kind), s in sorted(self.oracle.items())}
        self.ev["oraclePageRule"] = {f"{a}|{vk}|{kind}": x for (a, vk, kind), x in sorted(self.page_oracle.items())}
        for (a, vk, kind), x in sorted(self.page_oracle.items()):
            if x["dataEndpoint"] == 200:
                continue
            self.note("oracle", f"{a} -> {vk} {kind}: the data endpoint answers {x['dataEndpoint']} but the page {x['page']}: a pre-existing page / data-endpoint inconsistency, the "
                                f"annotation resolver follows the page rule")
        for alias, vk, kind, url in self.api_wider:
            self.fail("data-reads-in-project", f"{alias} reads {url.split('&startDate')[0]} (HTTP 200) of {vk} although the page itself does not offer that calendar to it - the data endpoint is wider than "
                                               f"the page inside ONE Project (ScopeFilterService.cs:143-148: a View*Molecule grant of any scope opens any molecule)")

    def page_rule(self, kind, v, url):
        """(page url, pattern) of the page that RENDERS the calendar of ``kind``: it offers the target as the selected option when its own rule lets the caller view it."""
        i, start = v.ids, self.w.d(0)
        if kind == "chores":
            return f"/Calendar/Chores?Start={start}&MoleculeId={i['molecule']}", rf'<option value="{i["molecule"]}" selected="selected"'
        if kind == "overview":
            return f"/Calendar/Team?Start={start}&SelectedCompanyId={i['desk']}", rf'<option value="{i["desk"]}" selected="selected"'
        if kind.startswith("shifts"):
            jt = re.search(r"jobTypeId=(\d+)", url).group(1)
            return (f"/Calendar/Shifts?Start={start}&Mode=shift&MoleculeId={i['molecule']}&JobTypeId={jt}",
                    rf'<select[^>]*id="moleculeSelect"[^>]*>(?:(?!</select>).)*<option value="{i["molecule"]}" selected="selected"')
        return None

    def oracle_one(self, actor, v, kind, url):
        r = actor.get(url, limit=2000)
        status = r.status
        rule = self.page_rule(kind, v, url)
        # The annotation resolver mirrors the PAGE's rule for a calendar (Shifts: ShiftCalendarAccess, Chores: ViewChores / AssignChores molecules, Overview: the Team projection's
        # shift-visible desks), not the stricter / wider data endpoint behind it (ScopeFilterService).  The page that RENDERS the target is therefore the oracle; where the data
        # endpoint disagrees, that is recorded.
        if rule is not None and (status != 200 or kind.startswith("shifts")):
            pr = actor.get(rule[0], limit=3_000_000)
            offered = pr.status == 200 and not pr.denied_page and re.search(rule[1], pr.text or "", re.S) is not None
            if status != 200 and offered:
                self.page_oracle[(actor.alias, v.key, kind)] = {"dataEndpoint": status, "page": "offers the target (the data endpoint refuses it)"}
                status = 200
            elif status == 200 and not offered:
                self.page_oracle[(actor.alias, v.key, kind)] = {"dataEndpoint": status, "page": "does not offer the target (the data endpoint serves it)"}
                self.api_wider.append((actor.alias, v.key, kind, url))
                status = 403
        self.oracle[(actor.alias, v.key, kind)] = status

    def oracle_control(self, actor, v, kind, url):
        r = actor.get(url, limit=2000)
        if r.status != 200:
            self.unproven.append(f"oracle control {v.key}/{kind}: {actor.alias} got HTTP {r.status} from the page's data endpoint (the parity check of that calendar proves nothing)")

    # ---- the attacks ---------------------------------------------------------------------------------------------------------
    def expectation(self, actor, v, p, cross):
        if cross:
            return p.expect, "cross-project"
        st = self.oracle.get((actor.alias, v.key, p.scope_kind))
        if st is None:
            return None, "no-oracle"
        if st != 200:
            return (404,), f"page-refused({st})"
        if p.kind == "write" and (actor.alias, v.key, p.scope_kind) in self.page_oracle and p.scope_kind == "overview":
            return (403, 404), "team-projection(read-only)"      # a desk the caller reaches only through Team is read-only (RD-06): the write is refused, never stored
        return None, "page-allows"

    def attack_one(self, actor, v, p, cross):
        exp, basis = self.expectation(actor, v, p, cross)
        if not cross and p.kind == "write" and exp is None:
            return                               # a writer-capable stranger of that calendar: no write attack (it would change the victim's data legitimately)
        atk = f"{K.ATTACK}-{actor.alias}"
        body = p.fill(atk) if p.body is not None else None
        r = actor.call(p.method, p.url, body, limit=4000)
        status = "denied-page" if r.denied_page else r.status
        verdict = "info"
        leaks = []
        if exp is not None:
            leaks = v.leaks(r.text)
            if r.denied_page or r.status not in exp or leaks:
                verdict = "FAIL"
                self.fail("table", f"{actor.alias} -> {v.key} {p.pid}: HTTP {status} {short(r)} expected {list(exp)} ({basis}) leaks={leaks}")
            else:
                verdict = "ok"
        elif r.status == 200 and cross:
            verdict = "recorded"
        self.rows.append([actor.alias, v.key, p.pid, p.surface, basis, list(exp) if exp else None, status, verdict])

    def run_attacks(self):
        world, queues = self.world, collections.defaultdict(collections.deque)
        strangers = self.strangers()
        for alias in strangers:
            actor = world.actor(alias)
            for v in self.vlist:
                cross = v.project != actor.project
                if not cross and alias in v.controllers():
                    continue
                probes = self.probes[v.key] if cross and v.key in ("P2", "P1M1") else [p for p in self.probes[v.key] if p.pid.startswith(REDUCED)]
                for p in probes:
                    if p.pid.startswith("w/draft") and not cross:
                        continue
                    queues[actor].append(partial(self.attack_one, actor, v, p, cross))
        p2 = world.actor(K.P2_ALIAS)
        for v in self.vlist:
            if v.project == p2.project:
                continue
            probes = self.probes[v.key] if v.key == "P1M1" else [p for p in self.probes[v.key] if p.pid.startswith(REDUCED)]
            for p in probes:
                queues[p2].append(partial(self.attack_one, p2, v, p, True))
        total = sum(len(q) for q in queues.values())
        t0 = time.monotonic()
        K.run_queues(queues)
        self.ev["attackTasks"] = {"planned": total, "rows": len(self.rows), "seconds": round(time.monotonic() - t0, 1),
                                  "paced": {a.alias: round(a.paced, 1) for a in world.actors.values() if a.paced}}

    def check_rows_against_controls(self):
        """A stranger's refusal counts only where the control was served."""
        bad = {(vk, pid) for (vk, pid), st in self.controls.items() if st not in (200, 201, 204, 409)}
        self.ev["unprovenControls"] = sorted(f"{vk} {pid}" for vk, pid in bad)
        if bad:
            for line in self.unproven[:40]:
                self.fail("unproven", line)

    def check_untouched(self):
        d1 = D.victim_digest(self.scope_keys)
        self.ev["digestAfterAttacks"] = d1
        if d1["sha"] != self.digest0["sha"]:
            self.fail("table", f"the victims' annotation rows changed during the attacks: {self.digest0} -> {d1}")
        rows = D.attack_rows()
        self.ev["attackRows"] = rows
        if any(rows.values()):
            self.fail("table", f"rows holding an attack text exist after the attacks (a stranger's write was stored): {rows}")

    def twins(self):
        """NT-54: a foreign id answers like an id that does not exist (status, content type and body), for four kinds of stranger.
        One probe per surface and victim (the same code path answers the others)."""
        world, out = self.world, []
        pat = re.compile(r"(noteId|draftSessionId|note|freeText|id)=\d+")
        queues = collections.defaultdict(collections.deque)
        for alias in ("nogrants", OWNER, "areaadmin", "moladmin_ella"):
            if alias not in self.strangers():
                continue
            actor = world.actor(alias)
            for v in (self.victims["P2"], self.victims["P1M1"]):
                cross = v.project != actor.project
                if not cross and (alias in v.controllers() or (alias, v.key, "shifts") not in self.oracle):
                    continue
                seen = set()
                for p in self.probes[v.key]:
                    if (p.surface, p.scope_kind) in seen:
                        continue
                    body = None if p.body is None else json.loads(json.dumps(p.body).replace("{ATK}", "QA01ATK-twin"))
                    twin_url = pat.sub(lambda m: f"{m.group(1)}=99999999", p.url) if p.method == "GET" else p.url
                    twin_body = None if body is None else dict(body, **{k: 99999999 for k in ("noteId", "draftSessionId") if k in body})
                    if twin_url == p.url and twin_body == body:
                        continue                                   # no id in the request: nothing to compare
                    if not cross and self.oracle.get((alias, v.key, p.scope_kind)) == 200:
                        continue                                   # a persona that may read that calendar legitimately sees a difference
                    seen.add((p.surface, p.scope_kind))
                    queues[actor].append(partial(self.twin_one, actor, v, p, body, twin_url, twin_body, out))
        K.run_queues(queues)
        self.ev["twins"] = {"pairs": len(out), "different": [r for r in out if not r[5]]}

    def twin_one(self, actor, v, p, body, twin_url, twin_body, out):
        a = actor.call(p.method, p.url, body, limit=2000)
        b = actor.call(p.method, twin_url, twin_body, limit=2000)
        same = (a.status, a.ct, a.text) == (b.status, b.ct, b.text)
        out.append([actor.alias, v.key, p.pid, a.status, b.status, same])
        if not same:
            self.fail("indistinguishable", f"{actor.alias} -> {v.key} {p.pid}: a foreign id answers {short(a)}, a missing id answers {short(b)} (NT-54)")

    # ------------------------------------------------------------------------------------------------- drafts (CommitDraft / DiscardDraft)
    def drafts(self):
        w = self.world
        v1, v4 = self.victims["P1M1"], self.victims["P2"]
        s1, s4 = v1.draft.get("session"), v4.draft.get("session")
        c1, c4 = v1.draft.get("changeFt"), v4.draft.get("changeFt")
        if not (s1 and s4 and c1 and c4):
            self.fail("drafts", f"the draft fixtures are incomplete: {v1.draft} / {v4.draft}")
            return
        oren, mgr = w.actor(v1.writer_alias), w.actor(K.P2_ALIAS)
        h = "/Calendar/Table?handler="
        res = {}
        before = db.scalar("SELECT COUNT(*) FROM DraftAnnotationChanges")
        digest = D.victim_digest(self.scope_keys)
        # A) one's own session with a foreign changeId: 400 INVALID_ANNOTATION_RESOLUTIONS, everything stays (NT-54)
        for label, actor, own, foreign in (("p2_commit_with_p1_change", mgr, s4, c1), ("p1_commit_with_p2_change", oren, s1, c4)):
            r = actor.post(h + "CommitDraft", {"draftSessionId": own, "annotationResolutions": [{"changeId": foreign, "choice": "keepLive"}]})
            res[label] = short(r)
            err = (r.json or {}).get("error") if isinstance(r.json, dict) else None
            if r.status != 400 or err != "INVALID_ANNOTATION_RESOLUTIONS":
                self.fail("drafts", f"{label}: HTTP {r.status} error={err!r}, expected 400 INVALID_ANNOTATION_RESOLUTIONS")
        # B) somebody else's session: refused like an unknown id, never applied
        unknown = {}
        for alias in ("nogrants", OWNER, "moladmin_ella", "areaadmin"):
            if alias not in w.actors:
                continue
            actor = w.actor(alias)
            for handler in ("CommitDraft", "DiscardDraft"):
                a = actor.post(h + handler, {"draftSessionId": s4})
                b = actor.post(h + handler, {"draftSessionId": 99999999})
                res[f"{alias}:{handler}"] = [a.status, b.status]
                if a.status in (200, 201, 204) or a.status != b.status:
                    self.fail("drafts", f"{alias} {handler} of a Project-2 session: HTTP {a.status}, an unknown session answers {b.status}")
        for handler in ("CommitDraft", "DiscardDraft"):
            a = mgr.post(h + handler, {"draftSessionId": s1})
            b = mgr.post(h + handler, {"draftSessionId": 99999999})
            res[f"p2:{handler}"] = [a.status, b.status]
            if a.status in (200, 201, 204) or a.status != b.status:
                self.fail("drafts", f"the Project-2 manager {handler} of a Project-1 session: HTTP {a.status}, an unknown session answers {b.status}")
        # C) both sessions are still active, nothing was applied or dropped
        status = {sid: db.scalar("SELECT Status FROM DraftSessions WHERE Id = ?", (sid,)) for sid in (s1, s4)}
        res["sessionStatus"] = status
        if any(st != 0 for st in status.values()):
            self.fail("drafts", f"a draft session is no longer active after the refused commits / discards: {status}")
        if db.scalar("SELECT COUNT(*) FROM DraftAnnotationChanges") != before:
            self.fail("drafts", "the staged annotation changes changed during the refused commits")
        if D.victim_digest(self.scope_keys)["sha"] != digest["sha"]:
            self.fail("drafts", "annotation rows changed during the refused commits")
        self.ev["drafts"] = res

    # ------------------------------------------------------------------------------------------------- hub
    def hub(self):
        w, ids = self.world, self.world.ids
        v1, v4 = self.victims["P1M1"], self.victims["P2"]
        p1 = [f"shifts-{ids.mol}-{ids.jt}", f"shifts-{ids.mol}-0", f"chores-{ids.mol}", f"oncall-{ids.area}", f"overview-{ids.desk}"]
        i4 = v4.ids
        p2 = [f"shifts-{i4['molecule']}-{i4['jobType']}", f"shifts-{i4['molecule']}-0", f"chores-{i4['molecule']}", f"oncall-{i4['area']}", f"overview-{i4['desk']}"]
        strangers = [a for a in (OWNER, "nogrants", "kabar_hir", "areaadmin", "dir_alhut") if a in w.actors]
        listeners = {a: p2 for a in strangers}
        listeners[K.P2_ALIAS] = p1 + p2            # a Project-2 stranger to the Project-1 groups, and the control of the Project-2 events
        listeners[v1.writer_alias] = p1            # the control of the Project-1 events
        states = {}
        for alias, groups in listeners.items():
            page = w.actor(alias).page
            page.add_script_tag(url="/lib/signalr/signalr.min.js")
            states[alias] = page.evaluate(K.HUB_JS, groups)
        self.ev["hubStates"] = states
        for alias, st in states.items():
            if st != "Connected":
                self.fail("hub", f"the listener of {alias} is {st}")
        # writes in both Projects: annotation events + the legacy events of the same groups
        writes = {}
        for v in (v1, v4):
            writer = w.actor(v.writer_alias)
            for name in ("shifts_header", "chores_person", "overview_person"):
                cell = v.cells.get(name)
                if cell is None:
                    continue
                ver = db.scalar("SELECT Version FROM CalendarFreeTexts WHERE Id = ?", ((v.ft.get(name) or {}).get("id"),)) or 0
                r = writer.post(K.API + "FreeText", cell.body(text=f"QA01HUB {v.key} {name}", baseVersion=ver))
                writes[f"{v.key} FreeText {name}"] = r.status
                if r.status != 200:
                    self.fail("hub", f"{v.key} {name}: FreeText {r.status} {short(r)}")
            d = self.w.d
            r = D.post_override(writer, "/Api/Calendar/QuickAddChore", {"date": d(8), "assigneeId": v.ids["subject"], "title": f"QA01HUB {v.key} chore", "notes": None, "moleculeId": v.ids["molecule"]})
            writes[f"{v.key} QuickAddChore"] = [r.status, common.redact(r.text[:80])]
            r = D.post_override(writer, "/Api/Calendar/QuickAddOnDuty", {"date": d(9), "assigneeId": v.ids["subject"], "onDutyType": 0})
            writes[f"{v.key} QuickAddOnDuty"] = [r.status, common.redact(r.text[:80])]
        self.ev["hubWrites"] = writes
        # events of one connection arrive in order: the control listeners hold the last event of their Project, then whatever a stranger was to get is there
        oren_page, mgr_page = w.actor(v1.writer_alias).page, w.actor(K.P2_ALIAS).page
        control_js = "() => window.__qaEvents.filter(e => e.ev === 'AnnotationChanged').length >= 3 && window.__qaEvents.some(e => e.ev === 'OnCallChanged')"
        got1 = ui.observe(oren_page, control_js, ms=12000)
        got2 = ui.observe(mgr_page, control_js, ms=12000)
        if not got1:
            self.fail("hub", "the Project-1 control listener never received the annotation / on-call events - the realtime probe proves nothing")
        if not got2:
            self.fail("hub", "the Project-2 control listener never received the annotation / on-call events - the realtime probe proves nothing")
        for alias in strangers:
            ui.observe(w.actor(alias).page, "() => window.__qaEvents.some(e => e.ev !== 'joinError')", ms=1500)
        received = {}
        for alias in listeners:
            received[alias] = w.actor(alias).page.evaluate("() => window.__qaEvents.map(e => ({ ev: e.ev, args: e.args }))")
        scopes1 = [v1.scopes[k] for k in ("shifts", "chores", "onduty", "overview") if k in v1.scopes]
        for alias in strangers:
            events = [e for e in received[alias] if e["ev"] != "joinError"]
            if events:
                self.fail("hub", f"{alias} (Project 1) joined the Project-2 groups and received {[e['ev'] for e in events][:8]}")
        own_p2 = [e for e in received[K.P2_ALIAS] if e["ev"] != "joinError"]
        leaked = [e for e in own_p2 if "QA01HUB P1M1" in e["args"] or any(re.search(re.escape(sc) + r"(?![0-9])", e["args"]) for sc in scopes1)]
        if leaked:
            self.fail("hub", f"the Project-2 manager joined the Project-1 groups and received Project-1 events: {[e['ev'] for e in leaked][:8]}")
        if not [e for e in own_p2 if e not in leaked]:
            self.fail("hub", "the Project-2 manager's own listener received nothing of Project 2 (control)")
        self.ev["hub"] = {"received": {a: collections.Counter(e["ev"] for e in evs) for a, evs in received.items()},
                          "joinErrors": {a: [e for e in evs if e["ev"] == "joinError"][:3] for a, evs in received.items()}}
        for alias in listeners:
            w.actor(alias).page.evaluate("() => window.__qaConn ? window.__qaConn.stop() : null")

    # ------------------------------------------------------------------------------------------------- browser: Owner opens Project 2
    def browser_views(self):
        ctx = self.ctx
        v = self.victims["P2"]
        cx, page = ctx.login(OWNER)
        seen = []
        page.on("response", lambda r: seen.append((r.url.replace(ui.base(), ""), r.status)) if "/Api/Calendar/Annotations/" in r.url else None)
        page.on("dialog", lambda d: d.dismiss())
        out = {}
        for name, url in self.page_urls(v).items():
            seen.clear()
            resp = ui.goto(page, url, expect_ok=False)
            try:
                ui.wait_idle(page, timeout=8000)
            except Exception:  # noqa: BLE001 - a page that keeps a live connection open: the facts below are read anyway
                pass
            facts = page.evaluate(PAGES_JS)
            text = facts.pop("text")
            annot = sorted({(u.split("?")[0].rsplit("/", 1)[-1], s) for u, s in seen})
            out[name] = {"http": resp.status if resp else None, "path": facts["path"].split("?")[0], "grid": facts["grid"], "rows": facts["rows"], "markers": facts["markers"],
                         "annotationCalls": annot, "annotationText": bool(re.search(r"QA01P2\w* (FT|NOTE|staged|HUB)", text)),
                         "legacyText": bool(re.search(r"QA01P2\w* legacy", text)), "p2Names": v.leaks(text)[:3]}
            if re.search(r"QA01P2\w* (FT|NOTE|staged|HUB)", text):
                self.fail("browser", f"the Project-1 Owner's {name} page of Project 2 shows Project-2 annotation text")
            ok = [c for c in annot if c[1] == 200]
            if ok:
                self.fail("browser", f"the Project-1 Owner's {name} page of Project 2 got annotation data: {ok}")
        self.ev["ownerBrowserP2"] = out
        cx.close()

    # ------------------------------------------------------------------------------------------------- Notify (C5: mail sink)
    def notify(self):
        """C5: a real Notify through the mail sink.  A FRESH token (the controls and the hub writes changed the cell since the one of the seed): strangers replay it (never
        200, no mail), then its sender sends it and the sink must hold the mail."""
        w = self.world
        v1 = self.victims["P1M1"]
        path = self.mail_path
        if not path:
            self.fail("notify", "the lane has no mail sink: run_isolated.ps1 -Mail is required for the C5 check")
            return
        res = {"mailsBefore": len(mail_sink.read_mail(path))}
        res["preview"] = D.seed_token(w, v1)
        if not v1.notify_token:
            self.fail("notify", f"no Notify token for the sender: {res['preview']}")
            self.ev["notify"] = res
            return
        n0 = len(mail_sink.read_mail(path))
        for alias in (OWNER, K.P2_ALIAS, "nogrants"):
            if alias not in w.actors:
                continue
            r = w.actor(alias).post(K.API + "Notify", {"token": v1.notify_token})
            res[f"replay by {alias}"] = r.status
            if r.status in (200, 204):
                self.fail("notify", f"{alias} replayed the Notify token of the Project-1 sender: HTTP {r.status} {short(r)}")
        if len(mail_sink.read_mail(path)) != n0:
            self.fail("notify", "mail was sent although only strangers replayed the token")
        r = w.actor(v1.writer_alias).post(K.API + "Notify", {"token": v1.notify_token})
        res["send"] = short(r)
        if r.status != 200:
            self.fail("notify", f"the sender's own Notify: HTTP {r.status} {short(r)}")
        else:
            try:
                db.wait_for(lambda: len(mail_sink.read_mail(path)) > n0, timeout=30.0, interval=0.5, what="a mail in the sink")
            except TimeoutError:
                self.fail("notify", f"Notify answered 200 ({short(r)}) but the mail sink recorded nothing within 30 s")
            new = mail_sink.read_mail(path)[n0:]
            res["mailsSent"] = len(new)
            res["mail"] = [{"path": m.get("path"), "hasApiKey": m.get("has_apikey"), "bodyKeys": sorted((m.get("body") or {}).keys())[:8]} for m in new][:5]
            if "QA01P2" in json.dumps(new, ensure_ascii=False):
                self.fail("notify", "a Project-2 marker is in the mail of the Project-1 Notify")
        self.ev["notify"] = res

    # ------------------------------------------------------------------------------------------------- axe over the chip details
    def axe_runner(self):
        if getattr(self, "_axe_run", None) is None:
            self._axe_run = AxeRun(self.ctx, self.world)
        return self._axe_run

    def axe_pages_off(self):
        """The three calendar pages under axe with the switch OFF, same persona and data: what is NOT caused by the switch (the attribution of the switch-ON page violations)."""
        self.ev["axeOff"] = self.axe_runner().pages_only()

    def axe(self):
        run = self.axe_runner()
        self.ev["axe"] = run.go(self.problems, self.notes, off=self.ev.get("axeOff") or {})


    def finish(self):
        """Clean up what the run created (children first), compare, put the switch back."""
        world = self.world
        removed, left = D.cleanup(world, "QA-qa01-cleanup")
        self.ev["cleanup"] = {"removed": removed, "left": left}
        if any(left.values()):
            self.fail("cleanup", f"fixture rows left behind: {left}")
        if self.initial_switch is not None:
            try:
                self.switch(self.initial_switch)
            except Exception as ex:  # noqa: BLE001 - recorded
                self.fail("cleanup", f"the switch could not be put back to {self.initial_switch}: {ex}")
        self.ev["finalSwitch"] = self.flag_state()


    def report(self):
        ctx = self.ctx
        by = collections.defaultdict(lambda: collections.Counter())
        for persona, vk, pid, surface, basis, exp, status, verdict in self.rows:
            by[surface][verdict] += 1
        self.ev["byVerdict"] = {k: dict(v) for k, v in sorted(by.items())}
        self.ev["partition"] = {"rangesChecked": getattr(self, "partition_checked", 0), "rangesShowingOwnText": getattr(self, "partition_own", 0)}
        self.ev["problems"] = self.problems
        self.ev["notes"] = self.notes
        self.ev["actors"] = {a.alias: {"calls": a.calls, "pacedSeconds": round(a.paced, 1)} for a in self.world.actors.values()}
        ctx.save("summary", self.ev)
        ctx.save("rows", {"columns": ["persona", "victim", "probe", "surface", "basis", "expected", "observed", "verdict"], "rows": self.rows})
        print(f"qa01: {len(self.rows)} stranger probes, {len(self.problems)} problem(s), {len(self.notes)} note(s)")


AXE_JS = """async (sel) => {
  const r = await window.axe.run(sel ? document.querySelector(sel) : document);
  const clip = (t) => (t || '').replace(/\\s+/g, ' ').slice(0, 170);
  return { version: window.axe.version, passes: r.passes.length, incomplete: r.incomplete.length,
           violations: r.violations.map(v => ({ rule: v.id, impact: v.impact, nodes: v.nodes.length,
             first: v.nodes.slice(0, 6).map(n => ({ target: (n.target || []).join(' ').slice(0, 120), html: clip(n.html) })) })) };
}"""


class AxeRun(DetailsRun):
    """The details popover of a shift, a chore and a duty chip under axe (EVT-04 review M-3): a bypass_csp context (axe is injected from lib/axe.min.js).
    Per chip: the page WITHOUT the popover (what the switch-ON page already has), the popover alone, the page WITH the popover; a violation counts against the details only when
    it is inside the popover or new once the popover is open."""

    def __init__(self, ctx, world):
        super().__init__(ctx, "qa01", "qa01-axe")
        self.world = world

    def page(self, persona):
        if persona not in self.pages:
            _, page = self.ctx.login(persona, bypass_csp=True)
            self.hook(page, persona)
            self.pages[persona] = page
        return self.pages[persona]

    @staticmethod
    def axe(page, selector=None):
        ui.inject_axe(page)
        return page.evaluate(AXE_JS, selector)

    def pages_only(self):
        self.start = self.world.w.d(0)
        out = {}
        for view in ("shift", "chores", "oncall"):
            self.open_view(PERSONA, view)
            out[view] = self.axe(self.page(PERSONA), None)
        return out

    def go(self, problems, notes, off=None):
        ids, w = self.ids, self.world.w
        off = off or {}
        targets = [("shift", "shift", f"shift-{ids.st_afternoon}", w.d(5)), ("chore", "chores", f"user-{ids.subject}", w.d(1)), ("duty", "oncall", "dutytype-0", w.d(2))]
        self.start = w.d(0)
        out = {}
        for label, view, row_id, date in targets:
            res = {"found": False}
            try:
                self.open_view(PERSONA, view)
                page = self.page(PERSONA)
                chip = self.find_chip(page, row_id, date)
                if chip is None:
                    problems.append(f"[axe] {label}: no chip in {row_id} on {date}: the popover cannot be opened, the axe pass proves nothing")
                    out[label] = res
                    continue
                res["found"] = True
                before = self.axe(page, None)
                got = self.open_details(page, row_id, date, chip["i"])
                res["details"] = {"status": got["status"]}
                scoped = self.axe(page, ".assignment-details")
                whole = self.axe(page, None)
                res["pageWithoutPopover"] = before
                res["popover"] = scoped
                res["pageWithPopover"] = whole
                pre = {v["rule"]: v["nodes"] for v in before["violations"]}
                new = [v for v in whole["violations"] if v["nodes"] > pre.get(v["rule"], 0)]
                seen = {(v["rule"], n["target"]) for v in before["violations"] for n in v["first"]}
                res["newWithPopover"] = [{"rule": v["rule"], "impact": v["impact"], "nodes": v["nodes"] - pre.get(v["rule"], 0),
                                          "targets": [n["target"] for n in v["first"] if (v["rule"], n["target"]) not in seen]} for v in new]
                if scoped["violations"]:
                    problems.append(f"[axe] {label}: the details popover has axe violations {[(v['rule'], v['impact'], v['nodes'], [n['target'] for n in v['first']]) for v in scoped['violations']]}")
                if new:
                    problems.append(f"[axe] {label}: opening the popover adds axe violations to the {view} page: {res['newWithPopover']}")
                was = {v["rule"]: v["nodes"] for v in (off.get(view) or {}).get("violations", [])}
                if view in off:
                    pre = [(v["rule"], v["impact"], v["nodes"]) for v in before["violations"] if v["rule"] in was]
                    fresh = [(v["rule"], v["impact"], v["nodes"]) for v in before["violations"] if v["nodes"] > was.get(v["rule"], 0)]
                    res["pageViolationsAlsoWithSwitchOff"] = pre
                    res["pageViolationsOnlyWithSwitchOn"] = fresh
                    if pre:
                        notes.append(f"[axe] the {view} page has axe violations {pre} with the switch OFF as well (same persona, same data): not caused by the annotations or the details "
                                     "(host disk-space alert banner, toolbar date input, group counts)")
                    if fresh:
                        problems.append(f"[axe] {label}: the {view} page (no popover open) has axe violations only with the switch ON: {fresh}")
                elif before["violations"]:
                    notes.append(f"[axe] the {view} page without the popover has axe violations {[(v['rule'], v['impact'], v['nodes']) for v in before['violations']]} (no switch-OFF page pass to attribute them)")
                page.keyboard.press("Escape")
            except Exception as ex:  # noqa: BLE001 - recorded: the evidence of the other chips stays
                problems.append(f"[axe] {label}: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:200]}")
            out[label] = res
        return out


PERSONA = "moladmin_oren"


# ----------------------------------------------------------------------------------------------------------------------------- main
def run(ctx):
    r = Run(ctx)
    stages = r.stages
    try:
        r.setup()
        if "legacy" in stages:
            r.safe("legacy phase", r.legacy_phase)
        if "annot" in stages:
            r.safe("annotation setup", r.annot_setup)
            if r.probes:
                r.safe("controls (reads)", r.run_controls, False)
                r.safe("oracle", r.run_oracle)
                r.safe("attacks", r.run_attacks)
                r.safe("untouched", r.check_untouched)
                r.safe("twins", r.twins)
                if "drafts" in stages:
                    r.safe("drafts", r.drafts)
                if "pages" in stages:
                    r.safe("pages (annotations ON)", r.view_pages, "switch-on")
                    r.safe("browser views", r.browser_views)
                if "hub" in stages:
                    r.safe("hub", r.hub)
                if "notify" in stages:
                    r.safe("notify", r.notify)
                r.safe("controls (writes)", r.run_controls, True)
                r.safe("unproven", r.check_rows_against_controls)
                if "axe" in stages:
                    r.safe("axe", r.axe)
    finally:
        try:
            r.finish()
        finally:
            r.report()
    if r.problems:
        raise AssertionError(f"{len(r.problems)} problem(s):\n  " + "\n  ".join(r.problems[:60]) + ("\n  ..." if len(r.problems) > 60 else ""))
    return {"strangers": len(r.strangers()), "rows": len(r.rows), "notes": len(r.notes)}
