"""NT-73 / BV-11: persona capability matrix across the six calendar views + server-side probes (ported ``bv11_persona.py``).

Creates the persona fixtures first (``fixtures/bv11_fixtures.py``: A/B/C display notes, the on-duty-only manager, the
DepartmentLead), runs the matrix for 11 personas on the run's clean window, stores the NORMALIZED result as evidence and
compares it with ``baseline/personas_e02fd55.json`` (the persona regression diff of P0-07 / P0-09 / QA-01: only the
differences listed in ``baseline/always_on_delta.json`` are allowed).

Capture the baseline instead of comparing:  ``python capture_baselines.py personas``.
Not in the default selection (it writes fixtures and probes into the isolated DB):  ``run_e2e.py --tag persona``.
"""
import baselines
import db
import persona_matrix
from fixtures import bv11_fixtures

NAME = "bv11_persona"
TAGS = ("persona", "probe", "full")
DEFAULT = False


def run(ctx):
    window = db.clean_window(weeks=2)
    fixtures = bv11_fixtures.ensure_all(ctx.browser, window)
    matrix = persona_matrix.run_matrix(ctx.browser, window)
    current, result = baselines.check("personas", matrix, window, extra_meta={"fixtures": "bv11_fixtures"})
    ctx.save("personas_current", current)
    ctx.save("fixtures", fixtures)

    problems = []
    for alias, row in matrix["personas"].items():
        if "login" in row:
            problems.append(f"{alias}: {row['login']}")
            continue
        for view, info in row["views"].items():
            if isinstance(info, dict) and "error" in info:
                problems.append(f"{alias}/{view}: {info['error']}")
    assert not problems, "persona matrix could not be captured: " + "; ".join(problems)
    admin = matrix["personas"]["moladmin_oren"]["views"]
    assert admin["shifts_byshift"]["hasGrid"] and admin["shifts_byshift"]["qeToggle"], "the molecule admin lost its Shifts grid / Quick Entry"
    verdict = baselines.assert_matches("personas", result)
    return {"window": window.record(), "personas": len(matrix["personas"]), "baseline": verdict}
