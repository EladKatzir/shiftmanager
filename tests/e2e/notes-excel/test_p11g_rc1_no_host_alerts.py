"""Control run of ``test_rc1_recheck`` with the HOST's disk-space alerts removed from every page (``host_alerts.exclude_disk_alerts()``).

Why: the layout renders a sticky system-alert banner ("WARNING: Disk space is low (x% free).", below 10 % free; see ``host_alerts.py``) on every page of a
host whose disk is that full.  ``test_rc1_recheck`` RC1a taps a cell of the By Shift calendar on a 412 px phone in he-IL; on such a host the tap of the 412-he
"nokb/commit" and "kb/commit" iterations lands on the neighbouring row (the editor opens for the OFFLINE row instead of the night row), on every build tried
(the combined build and the Justice-only baseline alike).  Running the SAME test under the exclusion scope tells a host effect from a product effect: green here
and red in ``test_rc1_recheck`` = the banner.

Run: ``run_e2e.py --lane N --only "test_p11g_rc1_no_host_alerts*" [--arg cases=RC1a]`` (opt-in).  The evidence of the wrapped test is saved under its own name;
this file adds ``..._host_alerts.json`` (what was excluded, and in how many contexts).
"""
import host_alerts
import test_rc1_recheck as rc1

TAGS = ("rc1", "host-alerts")
DEFAULT = False


def run(ctx):
    with host_alerts.exclude_disk_alerts() as scope:
        try:
            result = rc1.run(ctx)
        finally:
            ctx.save("host_alerts", scope.meta_fields())
    return dict(result or {}, hostAlerts=scope.meta_fields())
