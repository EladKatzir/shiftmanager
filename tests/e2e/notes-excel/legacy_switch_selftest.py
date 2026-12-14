"""Offline self-test of ``legacy_switch.py`` (no browser, no instance, no database): the Owner-page flip and the SM_DB read are replaced by fakes.

    python legacy_switch_selftest.py        (exit 0 = all cases passed)

Not a spec (the runner only picks up ``test_*.py``): it proves the contract the specs rely on - which flips happen, in which order, and that
the flag is put back also when the block raises.
"""
import contextlib
import sys

import legacy_switch


class FakeCtx:
    browser = object()

    def __init__(self):
        self.notes = []


class World:
    """A fake instance: one flag row (``None`` = the flag does not exist) and the log of Owner-page flips."""

    def __init__(self, row, flip_ok=True, fail_after_off=False):
        self.row = row
        self.flips = []
        self.flip_ok = flip_ok
        self.fail_after_off = fail_after_off

    def set_flag(self, browser, flag, want_on, **_):
        assert flag == legacy_switch.FLAG
        self.flips.append(want_on)
        if not self.flip_ok and want_on is True:        # the restore fails
            raise RuntimeError("the Owner page is not reachable")
        changed = self.row != want_on
        self.row = want_on
        if self.fail_after_off and want_on is False:     # review FX-6 I-2: the Owner page SAVED, then a later step of set_flag raised
            raise RuntimeError("networkidle never came after the save")
        return {"changed": changed}


def run_case(row, body=None, flip_ok=True, fail_after_off=False):
    world = World(row, flip_ok, fail_after_off)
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


@case
def a_first_flip_that_fails_after_the_row_changed_is_still_put_back_and_its_error_is_not_masked():
    # review FX-6 I-2: set_flag saves through the Owner page and only then waits / asserts; a raise after the save leaves the row OFF.
    world, ctx, seen, raised = run_case(True, fail_after_off=True)
    assert isinstance(raised, RuntimeError) and "networkidle" in str(raised), raised
    assert world.flips == [False, True], world.flips
    assert world.row is True, "the lane's switch must be back ON"
    assert any("put back to ON" in n for n in ctx.notes), ctx.notes
    assert "body" not in seen and "initial" not in seen, "the block must not have run"


@case
def a_first_flip_that_fails_and_cannot_be_undone_raises_the_flips_own_error_and_notes_it():
    world, ctx, seen, raised = run_case(True, fail_after_off=True, flip_ok=False)
    assert isinstance(raised, RuntimeError) and "networkidle" in str(raised), raised
    assert any("was NOT put back to ON" in n for n in ctx.notes), ctx.notes


@case
def a_first_flip_that_fails_before_anything_changed_leaves_the_row_as_found():
    world = World(True)
    legacy_switch.switch_row = lambda: world.row

    def unreachable(browser, flag, want_on, **_):
        world.flips.append(want_on)
        if want_on is False:
            raise RuntimeError("the Owner page is not reachable")      # nothing was saved
        return {"changed": False}
    legacy_switch.set_switch.set_flag = unreachable
    ctx = FakeCtx()
    try:
        with legacy_switch.switch_off(ctx):
            raise SystemExit("the block must not run")
    except RuntimeError as ex:
        assert "not reachable" in str(ex)
    assert world.row is True and world.flips == [False, True], world.flips


def _closing(row, in_flight, flip_ok=True):
    """The pattern of capture_baselines.py: switch_off held in an ExitStack across a try/finally; close_stack in the finally."""
    world = World(row, flip_ok)
    legacy_switch.switch_row = lambda: world.row
    legacy_switch.set_switch.set_flag = world.set_flag
    ctx = FakeCtx()
    stack = contextlib.ExitStack()
    stack.enter_context(legacy_switch.switch_off(ctx))
    raised = None
    try:
        try:
            if in_flight:
                raise ValueError("a capture failed")
        finally:
            legacy_switch.close_stack(stack, ctx, sys.exc_info())
    except BaseException as ex:  # noqa: BLE001
        raised = ex
    return world, ctx, raised


@case
def a_capture_that_failed_keeps_its_own_error_when_the_restore_fails_too():
    # review FX-6 M-6: the restore error must not replace the error of the run.
    world, ctx, raised = _closing(True, in_flight=True, flip_ok=False)
    assert isinstance(raised, ValueError), raised
    assert any("was NOT put back to ON" in n for n in ctx.notes), ctx.notes


@case
def a_capture_that_failed_still_has_the_switch_put_back():
    world, ctx, raised = _closing(True, in_flight=True)
    assert isinstance(raised, ValueError), raised
    assert world.flips == [False, True] and world.row is True


@case
def a_clean_capture_whose_restore_fails_raises_the_restore_error():
    world, ctx, raised = _closing(True, in_flight=False, flip_ok=False)
    assert isinstance(raised, RuntimeError), raised
    assert any("was NOT put back to ON" in n for n in ctx.notes), ctx.notes


@case
def a_clean_capture_puts_the_switch_back():
    world, ctx, raised = _closing(True, in_flight=False)
    assert raised is None, raised
    assert world.flips == [False, True] and world.row is True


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
