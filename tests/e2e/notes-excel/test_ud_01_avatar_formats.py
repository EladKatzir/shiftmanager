"""UD-01 (always on, owner decision C1 / R83): the avatar upload decodes JPEG and PNG only; a refused upload changes nothing (R84).

Always-on fix, so this test has no switch: it must be GREEN on the build with UD-01 and RED on the base build without it
(``run_isolated.ps1 -Build <sha>`` for each, each on a FRESH copy).  It runs on the ISOLATED instance and its database only.

The bug: ``AvatarService.UploadAvatarAsync`` decoded with ImageSharp's DEFAULT configuration, which registers every decoder the library
ships (TIFF, BMP, GIF, WebP, ...).  The file extension and the client-sent Content-Type were the only format gates, so a TIFF named
``x.png`` and sent as ``image/png`` reached the TIFF decoder (SixLabors.ImageSharp 3.1.11 has a published BigTIFF advisory).  In
addition the old avatar was deleted BEFORE the decode, so a refused upload deleted the old avatar files while
``AppUser.AvatarFileName`` still pointed at them (R84).

Through the real ``/My/Profile`` form (file input + Save), as a seeded persona (``PERSONA``, who starts without an avatar):

 accept-png      a PNG upload is accepted (success dialog), the avatar and its thumbnail answer 200 as JPEG, ``AvatarFileName`` is set.
 refuse-<kind>   a TIFF / BMP / WebP named ``.png`` (``image/png``), a GIF named ``.jpg`` (``image/jpeg``) and a payload that is no image
                 at all are refused with the page's existing error dialog ("Invalid or corrupted image file"); afterwards the previously
                 accepted avatar and thumbnail still answer 200 with the SAME bytes and ``AvatarFileName`` is unchanged.  (R84 shows on
                 the "not an image" payload even on a build that accepts the other formats: the base build deletes the old avatar first.)
 accept-jpeg     a JPEG upload is still accepted and replaces the avatar (the bytes change).
 cleanup         the avatar is deleted through the page's own Delete button: no ``AvatarFileName``, no avatar file left to download.

Each of the two flows - LTR (en-US) and RTL (he-IL; the ``.AspNetCore.Culture`` cookie, set after the login) - runs all of it on a fresh
context.  A failing section is RECORDED as a problem and the run continues, so a RED run lists everything that is wrong.  No native dialogs
and no uncaught page errors are allowed.  The persona's stored ``PreferredLanguage`` is put back at the end (asserted).  The only residue of
the page's own save is ``Users.ProfileLastUpdated`` (the upload and the delete both stamp it; recorded in the evidence).
Evidence: ``<test>_evidence.json`` (every step: modal, DB row, served bytes) and ``<test>_posts.json`` (the POSTs of each flow).
Opt-in (``DEFAULT = False``): ``run_e2e.py --only "ud_01*"``.
"""
import base64
import hashlib

import db
import ui
from probe_kit import Section, check, has_hebrew, preferred_language, restore_preferred_language, set_culture

TAGS = ("ud-01", "security", "avatar")
DEFAULT = False

PERSONA = "nogrants"
CULTURES = {"ltr": "en-US", "rtl": "he-IL"}
REFUSED_MESSAGE = "Invalid or corrupted image file"   # the service's existing message (not localized there)

# 8x6 images made with Pillow (RGB), each kind of picture in its own color: the PNG is blue, the JPEG orange, the refused TIFF / BMP / GIF /
# WebP red - so an avatar replaced by any of them has different bytes than before.
FIXTURES = {
    "png": "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAGCAIAAABxZ0isAAAAFUlEQVR42mOU67nDgA0wMeAA9JAAAOTUAZJFJBlGAAAAAElFTkSuQmCC",
    "jpeg": ("/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAA0JCgsKCA0LCgsODg0PEyAVExISEyccHhcgLikxMC4pLSwzOko+MzZGNywtQFdBRkxOUlNSMj5aYVpQ"
             "YEpRUk//2wBDAQ4ODhMREyYVFSZPNS01T09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT0//wAARCAAGAAgD"
             "ASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAT/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/8QAFAEBAAAAAAAAAAAAAAAAAAAABv/EABQRAQAA"
             "AAAAAAAAAAAAAAAAAAD/2gAMAwEAAhEDEQA/AKABgkf/2Q=="),
    "tiff": ("SUkqAAgAAAAKAAABBAABAAAACAAAAAEBBAABAAAABgAAAAIBAwADAAAAhgAAAAMBAwABAAAAAQAAAAYBAwABAAAAAgAAABEBBAABAAAAjAAAABUB"
             "AwABAAAAAwAAABYBBAABAAAABgAAABcBBAABAAAAkAAAABwBAwABAAAAAQAAAAAAAAAIAAgACADIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzI"
             "HjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzI"
             "HjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjzIHjw="),
    "bmp": ("Qk3GAAAAAAAAADYAAAAoAAAACAAAAAYAAAABABgAAAAAAJAAAADEDgAAxA4AAAAAAAAAAAAAPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7I"
            "PB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7I"
            "PB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7IPB7I"),
    "gif": "R0lGODdhCAAGAIEAAMgePAAAAAAAAAAAACwAAAAACAAGAAAIDgABCBxIsKDBgwgTDgwIADs=",
    "webp": "UklGRiIAAABXRUJQVlA4TBYAAAAvB0ABAAdQjyKXp/8BgCD8b5uI6H8I",
}
MAGIC = {"png": b"\x89PNG\r\n\x1a\n", "jpeg": b"\xff\xd8\xff", "tiff": b"II*\x00", "bmp": b"BM", "gif": b"GIF8", "webp": b"RIFF"}

# (step, file name, Content-Type, payload kind): every extension and Content-Type is one the upload allows.
REFUSED = (
    ("tiff", "avatar.png", "image/png", "tiff"),
    ("bmp", "avatar.png", "image/png", "bmp"),
    ("webp", "avatar.png", "image/png", "webp"),
    ("gif", "avatar.jpg", "image/jpeg", "gif"),
    ("notimage", "avatar.png", "image/png", "text"),
)

MODAL_JS = r"""() => { const m = document.getElementById('js-feedback-modal');
  if (!m || !m.classList.contains('is-open')) return null;
  const t = m.querySelector('.modal__title'), msg = m.querySelector('.feedback-message');
  return { kind: (m.className.match(/modal--feedback-(\w+)/) || [])[1] || null, title: t ? t.textContent.trim() : '',
           message: msg ? msg.textContent.trim() : '' }; }"""
MODAL_OPEN_JS = r"""() => { const m = document.getElementById('js-feedback-modal'); return !!m && m.classList.contains('is-open'); }"""
MODAL_CLOSED_JS = r"""() => { const m = document.getElementById('js-feedback-modal'); return !m || !m.classList.contains('is-open'); }"""
PAGE_JS = r"""() => { const img = document.querySelector('.avatar-section img.avatar-img');
  return { lang: document.documentElement.lang, dir: document.documentElement.dir, avatarSrc: img ? img.getAttribute('src') : null,
           initials: !!document.querySelector('.avatar-section .avatar-initials'), deleteButton: !!document.querySelector('.avatar-controls button.btn-danger'),
           fileInput: !!document.querySelector('input[name="AvatarFile"]') }; }"""
SAVE = '.form-actions button.btn-primary[type="submit"]'
DELETE = ".avatar-controls button.btn-danger"


def payload(kind):
    return b"this is plain text, not an image" if kind == "text" else base64.b64decode(FIXTURES[kind])


def user_row(uid):
    rows = db.q("SELECT CompanyId, AvatarFileName, ProfileLastUpdated, PreferredLanguage FROM Users WHERE Id = ?", (uid,))
    return rows[0] if rows else None


def served(page, path):
    """GET ``path`` with the page's session: status, type and a short digest of the bytes (the bytes themselves stay out of the evidence)."""
    if not path:
        return None
    resp = page.request.get(ui.base() + path)
    body = resp.body()
    return {"path": path, "status": resp.status, "type": (resp.headers.get("content-type") or "").split(";")[0], "bytes": len(body),
            "sha": hashlib.sha256(body).hexdigest()[:16], "isJpeg": body[:3] == MAGIC["jpeg"]}


def avatar_state(page, uid):
    """The DB row plus what the full-size and thumbnail URLs answer right now."""
    row = user_row(uid)
    name = row["AvatarFileName"]
    base = f"/avatars/{row['CompanyId']}/"
    return {"avatarFileName": name, "full": served(page, base + name if name else None),
            "thumb": served(page, base + f"{uid}_thumb.jpg" if name else None), "profileLastUpdated": row["ProfileLastUpdated"]}


def close_modal(page):
    page.click('#js-feedback-modal [data-action="ok"]')
    ui.wait_fn(page, MODAL_CLOSED_JS)


def submit(page, click_selector):
    """Click ``click_selector`` (a submit button), wait for the POST's page and its feedback dialog, return the dialog (then close it)."""
    with page.expect_navigation(wait_until="domcontentloaded"):
        page.click(click_selector)
    ui.wait_fn(page, MODAL_OPEN_JS)
    modal = page.evaluate(MODAL_JS)
    close_modal(page)
    return modal


def upload(page, name, mime, data):
    ui.goto(page, "/My/Profile")
    page.set_input_files('input[name="AvatarFile"]', files=[{"name": name, "mimeType": mime, "buffer": data}])
    return submit(page, SAVE)


def remove_avatar(page, uid, problems, step, where):
    """Delete the avatar through the page's own Delete button; assert the row and the files are gone.  Returns the step record."""
    rec = {"step": step}
    ui.goto(page, "/My/Profile")
    if page.evaluate(PAGE_JS)["deleteButton"]:
        rec["modal"] = submit(page, DELETE)
        check(problems, (rec["modal"] or {}).get("kind") == "success", f"{where}/{step}: deleting the avatar answered {rec['modal']}")
    rec["state"] = avatar_state(page, uid)
    row = user_row(uid)
    check(problems, row["AvatarFileName"] is None, f"{where}/{step}: AvatarFileName is {row['AvatarFileName']!r} after the delete")
    for key in ("full", "thumb"):
        got = rec["state"][key]
        check(problems, got is None, f"{where}/{step}: {key} still resolvable: {got}")
    rec["filesGone"] = {}
    for label, path in (("full", f"/avatars/{row['CompanyId']}/{uid}.jpg"), ("thumb", f"/avatars/{row['CompanyId']}/{uid}_thumb.jpg")):
        got = served(page, path)
        rec["filesGone"][label] = got
        check(problems, got["status"] != 200, f"{where}/{step}: {label} file {path} still answers 200 after the delete")
    return rec


def run_flow(ctx, flow, uid, problems, ev, page_errors, dialogs, langs):
    culture, rtl = CULTURES[flow], flow == "rtl"
    out = ev.setdefault(flow, {"culture": culture, "steps": []})
    posts = []
    context = ctx.new_context()
    page = ui.login(context, PERSONA)
    langs.setdefault("afterLogin", preferred_language(uid))
    set_culture(context, culture)                    # AFTER the login: the login rewrites the cookie from the stored preference
    page.on("pageerror", lambda e: page_errors.append(f"{flow}: {e}"))
    page.on("dialog", lambda d: (dialogs.append(f"{flow}: {d.type}: {d.message}"), d.dismiss()))
    page.on("response", lambda r: posts.append({"method": r.request.method, "url": r.url.replace(ui.base(), ""), "status": r.status})
            if r.request.method != "GET" else None)
    steps = out["steps"]
    try:
        with Section(problems, f"{flow}/start"):
            ui.goto(page, "/My/Profile")
            st = page.evaluate(PAGE_JS)
            out["start"] = {"page": st, "state": avatar_state(page, uid)}
            check(problems, st["lang"].startswith("he") == rtl and (st["dir"] == "rtl") == rtl,
                  f"{flow}/start: page lang/dir is {st['lang']!r}/{st['dir']!r}, the flow is {culture}")
            check(problems, st["fileInput"] and st["initials"] and out["start"]["state"]["avatarFileName"] is None,
                  f"{flow}/start: expected the profile form without an avatar: {out['start']}")

        # ------------------------------------------------------------------------------------------ a valid PNG is accepted
        good = {}
        with Section(problems, f"{flow}/accept-png"):
            modal = upload(page, "avatar.png", "image/png", payload("png"))
            state = avatar_state(page, uid)
            ui.goto(page, "/My/Profile")
            shown = page.evaluate(PAGE_JS)
            steps.append({"step": "accept-png", "modal": modal, "state": state, "page": shown})
            check(problems, modal and modal["kind"] == "success", f"{flow}/accept-png: the upload answered {modal}")
            check(problems, state["avatarFileName"] == f"{uid}.jpg", f"{flow}/accept-png: AvatarFileName is {state['avatarFileName']!r}")
            for key in ("full", "thumb"):
                got = state[key] or {}
                check(problems, got.get("status") == 200 and got.get("isJpeg"), f"{flow}/accept-png: the {key} avatar answers {got}")
            check(problems, shown["avatarSrc"] == (state["full"] or {}).get("path"), f"{flow}/accept-png: the page shows {shown['avatarSrc']!r}, not the served avatar")
            good = state
            ui.shot(page, f"ud_01_{flow}_accepted")

        # ------------------------------------------------------------------------------------------ everything else is refused, nothing changes
        for step, name, mime, kind in REFUSED:
            with Section(problems, f"{flow}/refuse-{step}"):
                check(problems, kind == "text" or payload(kind).startswith(MAGIC[kind]), f"{flow}/refuse-{step}: the fixture is not a {kind} file")
                modal = upload(page, name, mime, payload(kind))
                state = avatar_state(page, uid)
                steps.append({"step": f"refuse-{step}", "file": name, "contentType": mime, "modal": modal, "state": state})
                ok = check(problems, modal and modal["kind"] == "error" and modal["message"] == REFUSED_MESSAGE,
                           f"{flow}/refuse-{step}: expected the error dialog {REFUSED_MESSAGE!r}, the page answered {modal}")
                if modal and ok:
                    check(problems, has_hebrew(modal["title"]) == rtl, f"{flow}/refuse-{step}: the dialog title {modal['title']!r} does not follow the culture {culture}")
                check(problems, state["avatarFileName"] == good.get("avatarFileName"),
                      f"{flow}/refuse-{step}: AvatarFileName changed {good.get('avatarFileName')!r} -> {state['avatarFileName']!r}")
                for key in ("full", "thumb"):
                    before, now = good.get(key) or {}, state[key] or {}
                    check(problems, now.get("status") == 200 and now.get("sha") == before.get("sha"),
                          f"{flow}/refuse-{step}: the {key} avatar was {before.get('status')}/{before.get('sha')}, now {now.get('status')}/{now.get('sha')}")
                good = state          # each step is judged on its own: a build that accepted this one must not blame the next
                if step == "tiff":
                    ui.shot(page, f"ud_01_{flow}_refused_tiff")

        # ------------------------------------------------------------------------------------------ a valid JPEG is still accepted
        with Section(problems, f"{flow}/accept-jpeg"):
            modal = upload(page, "avatar.jpg", "image/jpeg", payload("jpeg"))
            state = avatar_state(page, uid)
            steps.append({"step": "accept-jpeg", "modal": modal, "state": state})
            check(problems, modal and modal["kind"] == "success", f"{flow}/accept-jpeg: the upload answered {modal}")
            check(problems, state["avatarFileName"] == f"{uid}.jpg", f"{flow}/accept-jpeg: AvatarFileName is {state['avatarFileName']!r}")
            for key in ("full", "thumb"):
                got, before = state[key] or {}, good.get(key) or {}
                check(problems, got.get("status") == 200 and got.get("isJpeg") and got.get("sha") != before.get("sha"),
                      f"{flow}/accept-jpeg: the {key} avatar did not change to the new picture ({before.get('sha')} -> {got.get('sha')}, {got.get('status')})")
    finally:
        with Section(problems, f"{flow}/cleanup"):
            steps.append(remove_avatar(page, uid, problems, "cleanup", flow))
        ctx.close_context(context, f"close {flow}")
        ctx.save(f"posts_{flow}", posts)


def run(ctx):
    sha = (ctx.cfg.build_sha or "unknown")[:7]
    problems, page_errors, dialogs = [], [], []
    uid = db.user_id(PERSONA)
    if uid is None:
        raise RuntimeError(f"the snapshot lacks the persona {PERSONA}")
    before = user_row(uid)
    if before["AvatarFileName"]:
        raise RuntimeError(f"{PERSONA} already has an avatar ({before['AvatarFileName']!r}): the probe could not put it back")
    ev = {"build": ctx.cfg.build_sha, "persona": PERSONA, "userId": uid, "before": before}
    langs = {"before": before["PreferredLanguage"]}
    try:
        for flow in ("ltr", "rtl"):
            run_flow(ctx, flow, uid, problems, ev, page_errors, dialogs, langs)
        with Section(problems, "restore-language"):
            # Every flow page is closed: make ONE request per persona in the culture it started with (NULL goes back to what a plain login stores).
            target = langs["before"] or langs["afterLogin"]
            context = ctx.new_context()
            page = ui.login(context, PERSONA)
            after = restore_preferred_language(page, uid, target)
            ctx.close_context(context, "close restore-language")
            ev["preferredLanguage"] = {"before": langs["before"], "afterLogin": langs["afterLogin"], "target": target, "after": after}
            check(problems, after == target, f"restore-language: {PERSONA} PreferredLanguage is {after!r}, expected {target!r}")
    finally:
        left = user_row(uid)
        ev["after"] = left
        check(problems, left["AvatarFileName"] is None, f"the run left AvatarFileName {left['AvatarFileName']!r} on {PERSONA}")
        if page_errors:
            problems.append(f"{len(page_errors)} uncaught JavaScript error(s): {page_errors[:3]!r}")
        if dialogs:
            problems.append(f"{len(dialogs)} native dialog(s): {dialogs[:3]!r}")
        ev["pageErrors"], ev["dialogs"], ev["problems"] = page_errors[:10], dialogs[:10], problems
        ctx.save("evidence", ev)
    assert not problems, f"{len(problems)} problem(s) on build {sha}:\n  - " + "\n  - ".join(problems[:60])
    return {"build": sha, "problems": 0, "steps": {f: len(ev[f]["steps"]) for f in CULTURES if f in ev}}
