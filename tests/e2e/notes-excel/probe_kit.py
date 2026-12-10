"""Shared building blocks of the P0 browser probes: recorded sections, checks and the culture / PreferredLanguage helpers.

A probe that should list EVERYTHING that is wrong on a RED build runs its blocks in ``Section`` (a failed wait or assertion is
recorded and the run continues) and states its expectations with ``check``.  The culture helpers follow the README's cookie
recipe: the app learns a user's preferred language from the ``.AspNetCore.Culture`` cookie on every authenticated request
(``PreferredLanguageLearningMiddleware``), so a probe that switches cultures puts the stored value back at the end.

New probes import these instead of defining their own copies (R76).  The older probes (p0_01b, p0_02, p0_03, p0_04, p0_08, p0_11)
still carry local copies; moving them here is a separate harness chore.
"""
import re

from playwright.sync_api import Error as PlaywrightError
from playwright.sync_api import TimeoutError as PlaywrightTimeout

import common
import db
import ui

CULTURE_COOKIE = ".AspNetCore.Culture"
RECORDED_ERRORS = (PlaywrightTimeout, PlaywrightError, AssertionError, RuntimeError, KeyError, TypeError, ValueError)


class Section:
    """Run a block of checks; a failed wait or assertion inside it is RECORDED in ``problems`` and the run continues.

    ``common.ConfigError`` (a harness safety refusal) is never recorded: it aborts the run, it is not a finding.  Exceptions outside
    ``RECORDED_ERRORS`` propagate too."""

    def __init__(self, problems, name):
        self.problems, self.name = problems, name

    def __enter__(self):
        return self

    def __exit__(self, et, ev, tb):
        if et is None or issubclass(et, common.ConfigError):
            return False
        if issubclass(et, RECORDED_ERRORS):
            first = " | ".join(l.strip() for l in str(ev).splitlines()[:20] if l.strip())[:1800]
            self.problems.append(f"{self.name}: section stopped by {et.__name__}: {first}")
            return True
        return False


def check(problems, cond, message):
    """Record ``message`` in ``problems`` unless ``cond`` holds.  Returns ``bool(cond)``."""
    if not cond:
        problems.append(message)
    return bool(cond)


def has_hebrew(text):
    """Does ``text`` hold at least one Hebrew letter?"""
    return bool(re.search(r"[֐-׿]", text or ""))


def preferred_language(user_id):
    """The user's stored ``PreferredLanguage`` (``None`` when never learned)."""
    return db.scalar("SELECT PreferredLanguage FROM Users WHERE Id = ?", (user_id,))


def set_culture(context, culture):
    """Pin a browser context to ``culture`` (e.g. ``en-US``, ``he-IL``).  Call it AFTER the login: the login rewrites the cookie from
    the user's stored preference."""
    context.add_cookies([{"name": CULTURE_COOKIE, "value": f"c={culture}|uic={culture}", "url": ui.base()}])


def restore_preferred_language(page, user_id, target):
    """Put ``user_id``'s stored ``PreferredLanguage`` back to ``target`` with ONE request in that culture from ``page`` (a page of the same
    user).  Returns the value stored afterwards; the caller asserts it.

    Close every other page of the user that still carries another culture first: while it lives, each of its requests (a live refresh)
    re-learns its own culture after this restore.  ``None`` cannot be stored through the app (every authenticated request stores the
    request culture), so pass what a plain login stores instead."""
    if not target:
        raise ValueError("restore_preferred_language needs a culture name; NULL cannot be stored through the app")
    set_culture(page.context, target)
    ui.goto(page, "/My")
    return preferred_language(user_id)
