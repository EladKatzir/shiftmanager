"""Offline self-test of ``legacy_switch.py`` (no browser, no instance, no database): the Owner-page flip and the SM_DB read are replaced by fakes.

    python legacy_switch_selftest.py        (exit 0 = all cases passed)

Not a spec (the runner only picks up ``test_*.py``): it proves the contract the specs rely on - which flips happen, in which order, and that
the flag is put back also when the block raises.
"""
import sys

import legacy_switch


class FakeCtx:
    browser = object()

    def __init__(self):
        self.notes = []


class World:
    """A fake instance: one flag row (``None`` = the flag does not exist) and the log of Owner-page flips."""

    def __init__(self, row, flip_ok=True):
        self.row = row
        self.flips = []
        self.flip_ok = flip_ok

    def set_flag(self, browser, flag, want_on, **_):
        assert flag == legacy_switch.FLAG
        self.flips.append(want_on)
        if not self.flip_ok and want_on is True:        # the restore fails
            raise RuntimeError("the Owner page is not reachable")
        changed = self.row != want_on
        self.row = want_on
        return {"changed": changed}


def run_case(row, body=None, flip_ok=True):
    world = World(row, flip_ok)
    legacy_switch.switch_row = lambda: world.row
    legacy_switch.set_switch.set_flag = world.set_flag
    ctx = FakeCtx()
    raised = None
    seen = {}
    try:
        with legacy_switch.switch_off(ctx) as initial:
            seen["initial"] = initial
            seen["rowInside"] = world.row
            if body:
                body()
    except BaseException as ex:  # noqa: BLE001 - the case inspects what came out
        raised = ex
    return world, ctx, seen, raised


def boom():
    raise ValueError("a spec step failed")


CASES = []


def case(fn):
    CASES.append(fn)
    return fn


@case
def on_is_flipped_off_for_the_block_and_restored():
    world, ctx, seen, raised = run_case(True)
    assert raised is None, raised
    assert seen == {"initial": True, "rowInside": False}, seen
    assert world.flips == [False, True], world.flips
    assert world.row is True
    assert any("switched OFF" in n for n in ctx.notes) and any("put back to ON" in n for n in ctx.notes), ctx.notes


@case
def off_is_left_alone():
    world, ctx, seen, raised = run_case(False)
    assert raised is None and world.flips == [] and world.row is False and seen["rowInside"] is False
    assert ctx.notes == []


@case
def a_database_without_the_flag_is_left_alone():
    world, ctx, seen, raised = run_case(None)
    assert raised is None and world.flips == [] and seen["initial"] is None
    assert ctx.notes == []


@case
def a_failing_block_still_puts_the_flag_back_and_its_error_is_not_masked():
    world, ctx, seen, raised = run_case(True, body=boom)
    assert isinstance(raised, ValueError), raised
    assert world.flips == [False, True] and world.row is True


@case
def a_failing_restore_is_recorded_and_raised_when_the_block_succeeded():
    world, ctx, seen, raised = run_case(True, flip_ok=False)
    assert isinstance(raised, RuntimeError), raised
    assert any("was NOT put back to ON" in n for n in ctx.notes), ctx.notes


@case
def a_failing_restore_never_masks_the_blocks_own_error():
    world, ctx, seen, raised = run_case(True, body=boom, flip_ok=False)
    assert isinstance(raised, ValueError), raised
    assert any("was NOT put back to ON" in n for n in ctx.notes), ctx.notes


@case
def the_flip_is_verified_against_the_database_row():
    world = World(True)
    legacy_switch.switch_row = lambda: True              # the page "saved", but SM_DB still says ON

    def lying_flag(browser, flag, want_on, **_):
        return {"changed": True}
    legacy_switch.set_switch.set_flag = lying_flag
    try:
        with legacy_switch.switch_off(FakeCtx()):
            raise SystemExit("the block must not run after a flip that did not take")
    except AssertionError as ex:
        assert "IsEnabled=True after the Owner page saved False" in str(ex), ex


def main():
    failed = 0
    for fn in CASES:
        try:
            fn()
            print(f"ok   {fn.__name__}")
        except BaseException as ex:  # noqa: BLE001
            failed += 1
            print(f"FAIL {fn.__name__}: {type(ex).__name__}: {ex}")
    print(f"{len(CASES) - failed}/{len(CASES)} passed")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
