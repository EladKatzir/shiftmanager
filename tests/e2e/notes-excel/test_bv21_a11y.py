"""BV-21 / 05 section 15: axe-core (local copy, ``bypass_csp`` context only) on the six calendar views for an LTR and an RTL persona,
plus the accessible names of the note-bearing elements (ported ``bv21_a11y.py``, relative dates).

Asserts that axe really ran (version 4.10.2, a result for every view) and - when ``baseline/axe_e02fd55.json`` exists and was
captured from the same frozen snapshot - the "no NEW violations" rule: a rule id that did not fail at e02fd55, or a rule that fails
on more nodes, is a failure; fewer violations are fine. The raw comparison (including improvements) is stored as evidence.

Capture the baseline:  ``python capture_baselines.py axe``.     Run:  ``python run_e2e.py --tag a11y``
"""
import axe_views
import baselines
import db
import host_alerts

NAME = "bv21_a11y"
TAGS = ("a11y", "full")
DEFAULT = False


def run(ctx):
    window = db.clean_window(weeks=2)
    with host_alerts.exclude_disk_alerts() as host:      # the same capture as ``capture_baselines.py axe``: no dependence on the host's free disk (HX-03)
        data = axe_views.capture(ctx, window)
    info = data.pop("_informational")
    current, result = baselines.check("axe", data, window, extra_meta={"informational": info, **host.meta_fields()})
    ctx.save("axe_current", current)
    assert len(data["views"]) == len(axe_views.PERSONAS) * 6, f"axe ran on {len(data['views'])} views, expected {len(axe_views.PERSONAS) * 6}"
    verdict = "no baseline file"
    if result is not None:
        golden = baselines.load_json(baselines.default_path("axe"))
        problems = axe_views.new_violations(golden["data"], current["data"])
        assert not problems, "new accessibility violations vs the e02fd55 baseline:\n  " + "\n  ".join(problems)
        verdict = f"no new violations ({result['total']} raw difference(s), {len(result['unlisted'])} outside the always-on delta)"
    return {"window": window.record(), "views": len(data["views"]),
            "violationRules": {k: len(v["violations"]) for k, v in data["views"].items()}, "baseline": verdict}
