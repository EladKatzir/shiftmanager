"""UI-04 phase B - browser E2E of the Cell Notes panel (feature switch ``FF_CALENDAR_ANNOTATIONS``).

The panel (``aside#calCellNotesAside``, ``calendar-cell-notes.js``), the full-screen page ``/Calendar/Notes``, ``GET .../CellLabels`` and the
note endpoints are exercised through the REAL UI as the right personas, and every refusal is compared with the answer for an unknown id.
Each case is a list of recorded problems in the evidence (a failed check is recorded and the run goes on, so a RED build lists everything
that is missing); the run fails when any case has a problem, a page error, a native dialog, a failed request nobody expected, a CSP
report, a fixture left behind, a changed switch / language or a DB digest that differs after the clean-up.

Cases (modules ``ui04_cases_ab.py`` ``ui04_cases_cde.py`` ``ui04_cases_fghi.py``, shared plumbing in ``ui04_kit.py``):

* ``A`` - switch OFF baseline: pages carry no Cell Notes markup / attributes / script / stylesheet, the notes page and every annotation endpoint
  (including ``CellLabels``) answer 404, Shift+F2 does nothing; the grid pages are hashed (``offBaseline``) and ``--arg compare=<other build's
  evidence json>`` compares them byte for byte with the other build's (RED fd975eb vs GREEN).
* ``B`` - open / close / placement: marker press and Shift+F2 open exactly ONE panel for the right anchor (title / identity from CellLabels,
  EN and HE), nothing else opens with it, four close paths with the focus back on the opener, the Escape ladder with the dirty guard, the deep
  link, docked >= 1100 px (R134: the grid narrows, no horizontal page scroll, columns stay reachable) / overlay below / full page <= 768 px.
* ``C`` - notes CRUD through the real UI: add, edit with the version check (conflict UI), delete + undo / restore by author / moderator, the
  placeholder of a deleted note, history, one POST per double press / held Enter, the 2000 limit (typed and pasted), hostile text.
* ``D`` - authorization parity: writer, a non-author colleague, the Team-only viewer, another desk / molecule: what the UI offers equals what the
  server allows, every offered action succeeds, a forbidden request answers like an unknown id, the Team-projection name gate of CellLabels.
* ``E`` - timestamps: shown in the viewer's local time (a context in a fixed foreign time zone), equal to the DB's UTC ``CreatedAt``, a ``Z`` on
  every endpoint.
* ``F`` - live updates: a second session adds / edits / deletes on the open cell; panel and marker follow without a reload, typed text and
  the focus stay.
* ``G`` - ``/Calendar/Notes``: the notes per persona, its links, the hidden person never named to the Team-only viewer, 100 notes, empty state.
* ``H`` - keyboard and accessibility: key map, tab order, focus ring, roles / names, axe (EN / HE x 1440 / 412), contrast light / dark, marker
  touch target (recorded), RTL docking and text isolation, the R135 overlap (recorded).
* ``I`` - served assets and console: the served script holds the expected literals, no console error, page error, unexpected failed request,
  native dialog or CSP report over the whole run.

Run: ``run_e2e.py --lane N --only "ui04*" [--arg compare=<evidence json of the other build>] [--arg cases=A,B] [--arg force=1]`` (opt-in; needs the switch row to
be flippable through the Owner page).  Fixtures are notes written through the app's own endpoints (each id remembered); the clean-up removes every
``CalendarCellNotes`` / ``CalendarCellNoteRevisions`` row created after the run started (children first) and the digest of the seven annotation tables
must equal its start value.  Messages hold ASCII only (the console is not UTF-8).
"""
import os
import time

import common
import db
from ui04_cases_ab import CasesAB
from ui04_kit import CASES, TABLES, Base, Section, err1, identity

try:
    from ui04_cases_cde import CasesCDE
except ImportError:      # pragma: no cover - during development only
    class CasesCDE:
        pass
try:
    from ui04_cases_fghi import CasesFGHI
except ImportError:      # pragma: no cover - during development only
    class CasesFGHI:
        pass

TAGS = ("ui-04", "cell-notes", "notes-panel", "annotations", "axe")
DEFAULT = False


class Run(CasesAB, CasesCDE, CasesFGHI, Base):
    pass


def run(ctx):
    r = Run(ctx)
    ev = r.ev
    ev.update(identity(__file__))
    wanted = [c.strip().upper() for c in (ctx.args.get("cases") or ",".join(c for c in CASES if c != "setup")).split(",") if c.strip()]
    bad = [c for c in wanted if c not in CASES or c == "setup"]
    if bad:
        raise common.ConfigError(f"--arg cases={ctx.args.get('cases')}: unknown case(s) {bad}")
    ev["casesRequested"] = wanted
    compare = ctx.args.get("compare")
    if compare and not os.path.isfile(compare):
        raise common.ConfigError(f"--arg compare={compare}: no such file")
    r.initial_switch = r.switch_row()
    ev["initialSwitch"] = r.initial_switch
    ev["port5199ListeningAtStart"] = bool(common.listening_pids(5199))
    ev["otherLaneListeningAtStart"] = bool(common.other_lane_listeners())
    before = after = None
    leftovers = None
    timing = {}
    try:
        with Section(r.problems["setup"], "setup"):
            if r.initial_switch:
                r.set_switch(False)
            before = db.table_digests(TABLES)
        r.switch_on = False
        if "A" in wanted:
            t0 = time.monotonic()
            r.case_a()
            if compare:
                with Section(r.problems["A"], "A6/compare"):
                    r.compare_baseline(compare)
            timing["A"] = round(time.monotonic() - t0, 1)
        if set(wanted) - {"A"}:
            with Section(r.problems["setup"], "setup/switch-on"):
                r.set_switch(True)
            with Section(r.problems["setup"], "setup/feature-probe"):
                r.probe_feature()
            for c in wanted:
                if c == "A":
                    continue
                if r.feature is False and not ctx.args.get("force"):
                    fp = ev.get("featureProbe") or {}
                    r.problems[c].append(f"{c}: not run - this build has no Cell Notes panel (typeof window.CalendarCellNotes = {fp.get('api')}, GET /Calendar/Notes = {fp.get('notesPageStatus')}, "
                                         f"GET CellLabels = {fp.get('cellLabelsStatus')}, /js/calendar-cell-notes.js = {fp.get('scriptBytes')}, markers on the page = {fp.get('markers')})")
                    continue
                fn = getattr(r, "case_" + c.lower(), None)
                t0 = time.monotonic()
                if fn is None:
                    r.problems[c].append(f"{c}: case not implemented in this file")
                    continue
                with Section(r.problems[c], f"{c}/case"):
                    fn()
                timing[c] = round(time.monotonic() - t0, 1)
    finally:
        ev["timingSeconds"] = timing
        ev["port5199ListeningAtEnd"] = bool(common.listening_pids(5199))
        for k in list(r.pages):
            r.drop_page(*k)
        try:
            if r.initial_switch is not None and r.switch_row() != r.initial_switch:
                r.set_switch(bool(r.initial_switch))
            elif r.initial_switch is None and r.switch_row():
                r.set_switch(False)
        except Exception as ex:  # noqa: BLE001 - recorded: the cleanup must still run
            ev["observations"].append({"what": "switch-restore-failed", "why": err1(ex)})
            r.problems["setup"].append(f"the switch was not put back to {r.initial_switch}: {err1(ex)}")
        try:
            leftovers = r.remove_fixtures()
        except Exception as ex:  # noqa: BLE001 - recorded; the run fails below
            leftovers = {"cleanupFailed": err1(ex)}
        try:
            r.restore_languages()
        except Exception as ex:  # noqa: BLE001 - recorded
            r.problems["setup"].append(f"the language restore failed: {err1(ex)}")
        after = db.table_digests(TABLES)
        ev["finalSwitch"] = r.switch_row()
    ev["cleanup"] = leftovers
    diff = db.diff_digests(before, after) if before is not None and after is not None else {"unknown": True}
    ev["digestDiff"] = diff
    cases = {}
    for case in CASES:
        probs = r.problems[case]
        ran = case == "setup" or case in wanted
        cases[case] = {"result": ("PASS" if not probs else "FAIL") if ran else "NOT RUN", "problems": probs}
    ev["cases"] = cases
    problems = [p for c, probs in r.problems.items() for p in probs]
    if r.page_errors:
        problems.append(f"uncaught page errors: {r.page_errors[:5]}")
    if r.dialogs:
        problems.append(f"native dialogs opened: {r.dialogs[:5]}")
    if leftovers and "cleanupFailed" in leftovers:
        problems.append(f"the cleanup itself failed: {leftovers['cleanupFailed']}")
    if leftovers and any(v for k, v in leftovers.items() if isinstance(v, int) and k != "unlabelledNotes"):
        problems.append(f"cleanup left fixtures behind: {leftovers}")
    if leftovers and leftovers.get("unlabelledNotes"):
        problems.append(f"{leftovers['unlabelledNotes']} note row(s) written during the run do not carry the run label (removed anyway)")
    if diff:
        problems.append(f"the DB digest of the annotation tables differs after the clean-up: {diff}")
    if r.initial_switch is not None and r.switch_row() != r.initial_switch:
        problems.append(f"the switch is {r.switch_row()}, it was {r.initial_switch} when the run started")
    langs = ev.get("languages") or {}
    for persona, rec in langs.items():
        if rec.get("error") or rec.get("after") != rec.get("target"):
            problems.append(f"the stored language of {persona} is {rec.get('after')}, expected {rec.get('target')} ({rec.get('error', '')})")
    ev["problems"] = problems
    ev["pageErrors"] = r.page_errors
    ev["dialogs"] = r.dialogs
    ev["consoleErrors"] = r.console_errors
    ev["unexpectedFailures"] = r.unexpected
    ev["deliberateFailures"] = {f"{m} {p} {s}": n for (m, p, s), n in r.deliberate.items()}
    ev["cspReports"] = r.csp
    ev["abortedRequests"] = {"count": r.aborted, "first": r.aborted_urls}
    ev["rateLimited429"] = r.rate_limited
    ctx.save("evidence", ev)
    sha7 = (ctx.cfg.build_sha or "unknown")[:7]
    summary = {c: v["result"] for c, v in cases.items()}
    assert not problems, f"{len(problems)} problem(s) on build {sha7} (cases: " + ", ".join(f"{c}={s}" for c, s in summary.items()) + "):\n  - " + "\n  - ".join(problems[:120])
    return {"build": sha7, "cases": summary, "cleanup": leftovers, "findings": len(ev["findings"])}
