"""Control run of ANOTHER test with the HOST's disk-space alerts removed from every page (``host_alerts.exclude_disk_alerts()``).

Why: the layout renders a sticky system-alert banner ("WARNING: Disk space is low (x% free).", below 10 % free; see ``host_alerts.py``) on every page of a host
whose disk is that full (``SystemAlertsViewComponent``; it takes ~37 px of every screen).  Two regression tests of the Justice round react to it, on every build tried
(the combined build and the Justice-only baseline alike), while they passed on a host with more than 10 % free:

* ``test_rc1_recheck`` RC1a: on a 412 px phone in he-IL the tap of the "412-he/nokb/commit" and "kb/commit" iterations lands on the neighbouring row;
* ``test_leg03_legacy_person_notes`` D/lead: ``Locator.hover`` of a note chip times out ("+" button / bottom-dock drag handle intercept pointer events).

Running the SAME test under the exclusion scope tells a host effect from a product effect: green here and red when run on its own = the banner.

Run: ``run_e2e.py --lane N --only "test_p11g_no_host_alerts*" --arg test=test_rc1_recheck`` (default ``test_rc1_recheck``; any other ``test_*.py`` stem of this folder works,
and ``--arg cases=...`` / the test's own args are handed on).  Opt-in.  The evidence of the wrapped test is saved under THIS test's name (``test_p11g_no_host_alerts_evidence.json`` ...); this file adds
``..._host_alerts.json`` (what was excluded, and in how many contexts).
"""
import importlib.util
import os

import common
import host_alerts

TAGS = ("host-alerts", "control")
DEFAULT = False
HERE = os.path.dirname(os.path.abspath(__file__))


def run(ctx):
    stem = (ctx.args.get("test") or "test_rc1_recheck").strip()
    path = os.path.join(HERE, stem + ".py")
    if not stem.startswith("test_") or not os.path.isfile(path) or stem == os.path.splitext(os.path.basename(__file__))[0]:
        raise common.ConfigError(f"--arg test={stem!r}: not another test_*.py file of {HERE}")
    spec = importlib.util.spec_from_file_location(stem, path)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    with host_alerts.exclude_disk_alerts() as scope:
        try:
            result = mod.run(ctx)
        finally:
            ctx.save("host_alerts", scope.meta_fields())
    return dict(result or {}, wrapped=stem, hostAlerts=scope.meta_fields())
