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
import host_alerts
import legacy_switch
import persona_matrix
from fixtures import bv11_fixtures

NAME = "bv11_persona"
TAGS = ("persona", "probe", "full")
DEFAULT = False


def run(ctx):
    """FX-6 (SH-03 review M5): the fixtures and probes seed day notes through the LEGACY endpoint, which answers 400 LEGACY_WRITE_DISABLED with the switch ON (the release seed): ``legacy_switch`` runs the spec with it OFF and puts it back."""
    with legacy_switch.switch_off(ctx):
        return _run(ctx)


def _run(ctx):
    window = db.clean_window(weeks=2)
    with host_alerts.exclude_disk_alerts() as host:      # the same capture as ``capture_baselines.py personas``: no dependence on the host's free disk (HX-03)
        fixtures = bv11_fixtures.ensure_all(ctx.browser, window)
        matrix = persona_matrix.run_matrix(ctx.browser, window)
    current, result = baselines.check("personas", matrix, window, extra_meta={"fixtures": "bv11_fixtures", **host.meta_fields()})
    ctx.save("personas_current", current)
    ctx.save("fixtures", fixtures)

    # (baselines.check already refused a payload holding a _harnessError marker: login / view / probe steps of the harness that failed)
    admin = matrix["personas"]["moladmin_oren"]["views"]
    assert admin["shifts_byshift"]["hasGrid"] and admin["shifts_byshift"]["qeToggle"], "the molecule admin lost its Shifts grid / Quick Entry"
    verdict = baselines.assert_matches("personas", result)
    return {"window": window.record(), "personas": len(matrix["personas"]), "baseline": verdict}
