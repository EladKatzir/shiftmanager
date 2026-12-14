"""FX-6 (QA-02b1 harness item 5): run the LEGACY steps of a spec with ``FF_CALENDAR_ANNOTATIONS`` OFF, whatever the instance was seeded with.

The release seed ships the switch ON. The always-on specs of the P0 round (p0_01b, p0_02, p0_03, p0_04, p0_11) and the golden / personas /
axe / outputs captures drive the LEGACY surfaces - the hidden Quick Entry toggle (``#quickEntryToggle``), the legacy day / person / Overview
notes, the pre-annotation cell markup - which the switch ON replaces. Under the release seed they therefore failed at their first legacy
step, and before this helper the only way to run them was to flip the flag by hand first.

    with legacy_switch.switch_off(ctx):
        ... the legacy steps ...

* Reads the flag row from SM_DB (global row: ``CompanyId IS NULL AND UserId IS NULL``). A database WITHOUT the flag (the golden build
  e02fd55 and every build before P0-05: they have no such switch, so they ARE the legacy surface) is left alone: nothing is flipped.
* ON -> flips it OFF through the real Owner -> Feature Flags page (``set_switch.set_flag``; no restart, the cache is re-warmed in the
  process), verifies the row, and runs the block.
* On the way out it puts the flag back to what it was (also when the block raised, and also when the FIRST flip raised after the Owner page had
  saved), verifies the row again, and records both flips in ``ctx.notes``. A restore that fails is recorded as a note and, when the block itself succeeded, raised: a run must never leave the
  shared instance in a state other than the one it found.
* A switch that was already OFF is not touched (neither flipped nor "restored").

The module has no browser of its own: it takes the run's ``ctx`` (``ctx.browser`` is what ``set_switch.set_flag`` needs).
"""
import contextlib

import db
import set_switch

FLAG = "FF_CALENDAR_ANNOTATIONS"
_ROW_SQL = "SELECT IsEnabled FROM FeatureFlags WHERE Name = ? AND CompanyId IS NULL AND UserId IS NULL"


def switch_row():
    """The global row of the flag in SM_DB: ``True`` / ``False``, or ``None`` when the database has no such flag (a build before the switch existed)."""
    rows = db.q(_ROW_SQL, (FLAG,))
    return None if not rows else bool(rows[0]["IsEnabled"])


def _flip(ctx, want_on):
    """Flips the flag through the Owner page and proves the DB row says so. -> the record for the notes."""
    res = set_switch.set_flag(ctx.browser, FLAG, want_on)
    row = switch_row()
    if row != want_on:
        raise AssertionError(f"SM_DB says {FLAG} IsEnabled={row} after the Owner page saved {want_on}")
    return {"want": want_on, "changed": bool(res.get("changed"))}


@contextlib.contextmanager
def switch_off(ctx):
    """Runs the block with the switch OFF and puts it back afterwards. Yields the state the instance had (``True`` / ``False`` / ``None``)."""
    initial = switch_row()
    # Review FX-6 I-2: "needs a restore" is decided BEFORE the flip. set_switch.set_flag saves through the Owner page (the row is OFF from then on)
    # and only afterwards waits for the page and asserts what it shows, and _flip checks the row: a raise in any of those steps comes AFTER the
    # save, so the flip's own failure must restore too. The restore is idempotent (ON -> ON changes nothing).
    flipped = bool(initial)
    try:
        if flipped:
            _flip(ctx, False)
            ctx.notes.append(f"{FLAG} was ON (the release seed): switched OFF for the legacy steps, it is put back at the end")
        yield initial
    except BaseException:
        if flipped:
            _restore(ctx, initial, raising=False)
        raise
    else:
        if flipped:
            _restore(ctx, initial, raising=True)


def close_stack(stack, ctx, exc_info):
    """Closes an ``ExitStack`` that holds ``switch_off`` (``capture_baselines.py``) from the ``finally`` of the run: ``close_stack(stack, ctx, sys.exc_info())``.

    ``ExitStack.close()`` would tell the switch there is no error, so a restore that fails would be RAISED and replace the error the run
    is already dying of (review FX-6 M-6). This hands the in-flight error to the stack: the switch is put back, a failed restore is only
    recorded, and the run's own error stays the one that propagates. Without an error in flight a failed restore is raised, as in ``switch_off``.
    The notes are printed when something went wrong, because a propagating error skips the caller's end-of-run listing of them.
    """
    try:
        stack.__exit__(*exc_info)
    except BaseException:
        _print_notes(ctx)
        raise
    if exc_info[1] is not None:
        _print_notes(ctx)


def _print_notes(ctx):
    for note in ctx.notes:
        print(f"NOTE: {note}")


def _restore(ctx, initial, raising):
    try:
        _flip(ctx, bool(initial))
        ctx.notes.append(f"{FLAG} put back to {'ON' if initial else 'OFF'}")
    except Exception as ex:  # noqa: BLE001 - recorded either way; raised only when nothing else is in flight
        ctx.notes.append(f"{FLAG} was NOT put back to {'ON' if initial else 'OFF'}: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:200]}")
        if raising:
            raise
