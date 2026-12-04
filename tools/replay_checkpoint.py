"""Select an offered Story checkpoint skip using the game's visible PC fail-screen button."""
import ctypes
from ctypes import wintypes
from io import BytesIO
import json
from pathlib import Path
import shutil
import subprocess
import time

from PIL import Image
from checkpoint_focus import capture_while_composed
import rdr2_mcp as bridge


class ReplaySkipUnavailable(RuntimeError):
    """An older bridge or a fail menu that is still opening cannot confirm the clipped label."""


def remaining(deadline, maximum):
    seconds = maximum if deadline is None else min(maximum, deadline - time.monotonic())
    if seconds <= 0:
        raise RuntimeError("Checkpoint setup reached its overall deadline")
    return seconds


def call(method, path, deadline):
    value = bridge.call(method, path, timeout=remaining(deadline, 5))
    if not value.get("ok"):
        raise RuntimeError(f"{path}: {value.get('error', 'unavailable')}")
    return value


def wait(check, seconds, detail, deadline):
    end = time.monotonic() + remaining(deadline, seconds)
    while time.monotonic() < end:
        value = check()
        if value:
            return value
        time.sleep(max(0, min(.4, end - time.monotonic())))
    raise RuntimeError(detail)


def button_words(words, action="Skip"):
    for i, word in enumerate(words[:-1]):
        following = words[i + 1]
        if word["text"].strip().lower() != action.lower() or following["text"].strip().lower() != "checkpoint":
            continue
        height = max(word["height"], following["height"])
        gap = following["x"] - word["x"] - word["width"]
        if abs(word["y"] - following["y"]) > height / 2 or not -2 <= gap <= height * 2:
            continue
        return word, following
    return None


def matches_keycap(image, word, action):
    """Recognize the keyboard glyph immediately following the OCR'd 'Checkpoint'."""
    from PIL import Image, ImageDraw
    if action not in ("Retry", "Skip"):
        return False
    height = round(word["height"])
    x, y = round(word["x"] + word["width"]), round(word["y"])
    if height < 5 or x < 0 or y < height:
        return False
    region = image.crop((x, y - height, x + 4 * height, y + 2 * height)).convert("L")
    white = region.point(lambda v: 255 if v >= 170 else 0)
    mid = height + height // 2
    start = next((i for i in range(height + 1) if white.getpixel((i, mid))), None)
    if start is None:
        return False
    ImageDraw.floodfill(white, (start, mid), 128)
    box = white.point(lambda v: 255 if v == 128 else 0).getbbox()
    w, h = box[2] - box[0], box[3] - box[1]
    reference_width = 30 if action == "Retry" else 45
    if not (height < h < 2.4 * height) or abs(w / h - reference_width / 29) > .15:
        return False
    normalized = region.crop(box).resize((reference_width, 29), Image.Resampling.BILINEAR)
    ink = normalized.point(lambda v: 255 if v < 125 else 0)

    def glyph(left, right, pattern, minimum_overlap):
        area = ink.crop((left, 0, right, 29))
        bounds = area.getbbox()
        if not bounds:
            return False
        shape = area.crop(bounds)
        size = len(pattern[0]), len(pattern)
        if any(abs(a - b) > 2 for a, b in zip(shape.size, size)):
            return False
        pixels = shape.resize(size, Image.Resampling.NEAREST).tobytes()
        expected = "".join(pattern)
        overlap = sum(bool(v) and p == "#" for v, p in zip(pixels, expected))
        union = sum(bool(v) or p == "#" for v, p in zip(pixels, expected))
        return overlap >= minimum_overlap * union

    if action == "Retry":
        enter = ("...................##",) * 7 + (".....#.............##", "...###.............##",
                 "..####.............##", "#####################", ".####################", "..####...............",
                 "....##...............")
        return glyph(0, 30, enter, .70)
    # The small side letter distinguishes Right Shift from the same arrow beside L.
    side_r = ("#####", "##.##", "##..#", "##..#", "##.##", "#####", "####.", "##.#.", "##.##", "##.##")
    shift = (".....###.....", "....##.##....", "...##...##...", "..##.....##..", ".##.......##.", "##.........##",
             "####.....####", ".###.....###.") + ("..##.....#...",) * 4 + ("..########...",)
    return glyph(0, 20, side_r, .80) and glyph(20, 45, shift, .65)


def covered_skip_word(image, words):
    """Only Skip and Retry end in 'Checkpoint' among short_update's four native fail-menu buttons."""
    matches = []
    for i in range(len(words) - 4):
        row = words[i:i + 5]
        if [w["text"].strip().upper() for w in row] != ["HECKPOINT", "RETRY", "CHECKPOINT", "CANCEL", "MISSION"]:
            continue
        fragment, checkpoint = row[0], row[2]
        height = checkpoint["height"]
        bottom = checkpoint["y"] + height
        if height < 5 or any(abs(w["y"] + w["height"] - bottom) > height / 4 for w in row):
            continue
        gaps = [b["x"] - (a["x"] + a["width"]) for a, b in zip(row, row[1:])]
        if not (2 * height < gaps[0] < 6 * height and 0 <= gaps[1] <= height
                and 2 * height < gaps[2] < 6 * height and 0 <= gaps[3] <= height):
            continue
        if matches_keycap(image, checkpoint, "Retry"):
            # Both labels use the same font. The clipped word retains its right edge and baseline.
            matches.append(dict(fragment, y=checkpoint["y"], height=height))
    return matches[0] if len(matches) == 1 else None


def client_bounds(u, hwnd):
    rect, origin = wintypes.RECT(), wintypes.POINT()
    if not u.GetClientRect(hwnd, ctypes.byref(rect)) or not u.ClientToScreen(hwnd, ctypes.byref(origin)):
        raise RuntimeError("Cannot locate the game client area")
    if rect.right <= 0 or rect.bottom <= 0:
        raise RuntimeError("The checkpoint menu has no visible client area")
    return origin.x, origin.y, origin.x + rect.right, origin.y + rect.bottom


def window_png(command, deadline, guard=None):
    flags = getattr(subprocess, "CREATE_NO_WINDOW", 0)
    if guard is None:
        data = subprocess.check_output(command, stderr=subprocess.PIPE, creationflags=flags, timeout=remaining(deadline, 4))
    else:
        end = time.monotonic() + remaining(deadline, 3)
        with subprocess.Popen(command, stdout=subprocess.PIPE, stderr=subprocess.PIPE, creationflags=flags) as child:
            try:
                while True:
                    guard()
                    try:
                        data, error = child.communicate(timeout=remaining(end, .05))
                        break
                    except subprocess.TimeoutExpired:
                        continue
                guard()
                if child.returncode:
                    raise subprocess.CalledProcessError(child.returncode, command, stderr=error)
            finally:
                if child.poll() is None:
                    child.kill()
                    child.communicate()
    with Image.open(BytesIO(data), formats=["PNG"]) as frame:
        return frame.convert("RGB")


def checkpoint_frame(winshot, hwnd, bounds, deadline, compose=None):
    # Windows Graphics Capture targets the HWND directly. Other windows and the taskbar never
    # take focus for the grab. Older FFmpeg builds can still use a fresh foreground DXGI frame.
    ffmpeg = shutil.which("ffmpeg")
    wgc_error = "FFmpeg was not found on PATH"
    timed_out = False
    if ffmpeg:
        source = f"gfxcapture=hwnd={int(hwnd)}:capture_border=0:capture_cursor=0:display_border=0,hwdownload,format=bgra"
        command = [ffmpeg, "-nostdin", "-hide_banner", "-loglevel", "error", "-filter_complex", source,
                   "-frames:v", "1", "-threads", "1", "-c:v", "png", "-f", "image2pipe", "pipe:1"]
        try:
            return window_png(command, deadline)
        except subprocess.TimeoutExpired as exc:
            wgc_error = f"gfxcapture timed out after {exc.timeout:.1f}s"
            timed_out = True
        except subprocess.CalledProcessError as exc:
            detail = (exc.stderr or b"").decode(errors="replace").strip().splitlines()
            wgc_error = f"gfxcapture exited {exc.returncode}: " + (" | ".join(detail[:3])[:400] if detail else "no diagnostic")
        except OSError as exc:
            wgc_error = f"gfxcapture image unavailable: {exc}"
    remaining(deadline, 1)
    try:
        image = winshot.foreground_dxgi(hwnd, bounds)
        dxgi_error = "window lost foreground" if winshot.user32.GetForegroundWindow() != hwnd else "no new monitor frame"
    except RuntimeError as exc:
        image, dxgi_error = None, str(exc)
    if image is None:
        if timed_out and compose is not None:
            try:
                return compose(lambda guard: window_png(command, deadline, guard))
            except (RuntimeError, OSError, subprocess.SubprocessError) as exc:
                raise RuntimeError(f"{wgc_error}; DXGI: {dxgi_error}; composed checkpoint capture: {exc}") from exc
        raise RuntimeError(f"Cannot capture a fresh checkpoint frame from HWND {hwnd}: {wgc_error}; DXGI: {dxgi_error}")
    return image


def read_button(winshot, hwnd, action, out, checkpoint, attempt, deadline, bounds, focused, compose):
    image = checkpoint_frame(winshot, hwnd, bounds, deadline, compose)
    focused()
    if client_bounds(winshot.user32, hwnd) != bounds or image.size != (bounds[2] - bounds[0], bounds[3] - bounds[1]):
        raise RuntimeError("Game viewport changed during checkpoint capture")
    suffix = "" if attempt == 1 else f"-{attempt}"
    path = out / f"checkpoint-{checkpoint}-{action.lower()}{suffix}.png"
    image.save(path)
    helper = Path(__file__).with_name("read_game_text.ps1")
    try:
        rows = subprocess.check_output(["powershell", "-NoProfile", "-File", str(helper), "-ImagePath", str(path.resolve())],
                                       text=True, creationflags=subprocess.CREATE_NO_WINDOW, timeout=remaining(deadline, 12))
    except subprocess.SubprocessError as exc:
        raise RuntimeError(f"Could not read the native skip button on {path.name}: {exc}") from exc
    return image, path, json.loads(rows)


def hold_button(u, action, focused, deadline):
    vk = 0x0D if action == "Retry" else 0xA1  # Enter or Right Shift, as verified above.
    if u.GetAsyncKeyState(vk) & 0x8000:
        raise RuntimeError(f"The key for {action} Checkpoint is already held")
    hold = 1.6
    if remaining(deadline, hold) < hold:
        raise RuntimeError("Insufficient time to hold the offered checkpoint key")
    scan = u.MapVirtualKeyW(vk, 0)
    u.keybd_event(vk, scan, 0, 0)
    try:
        end = time.monotonic() + hold
        while time.monotonic() < end:
            focused()
            time.sleep(min(.025, max(0, end - time.monotonic())))
    finally:
        u.keybd_event(vk, scan, 2, 0)


def press_button(action, out, checkpoint, verify_offer, deadline, *, verify_covered_skip=None):
    import winshot
    hwnd = winshot.find("Red Dead Redemption 2")
    u = winshot.user32
    u.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
    u.GetClientRect.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.RECT)]
    u.ClientToScreen.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.POINT)]

    def window_pid():
        pid = wintypes.DWORD()
        u.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
        return pid.value

    original_pid = window_pid()

    def focused():
        if not original_pid or window_pid() != original_pid or u.GetForegroundWindow() != hwnd:
            raise RuntimeError(f"Game focus or process changed before completing {action} Checkpoint")

    def cursor():
        pos = wintypes.POINT()
        return (pos.x, pos.y) if u.GetCursorPos(ctypes.byref(pos)) else None

    original_cursor = parked = None
    previous = u.GetForegroundWindow()
    read_deadline = time.monotonic() + remaining(deadline, 10)
    try:
        if previous != hwnd:
            verify_offer()
            if not original_pid or window_pid() != original_pid:
                raise RuntimeError("Game process changed before focusing the checkpoint menu")
            winshot.raise_window(hwnd)
            time.sleep(remaining(read_deadline, .35))
            focused()
        for attempt in range(1, 7):
            remaining(read_deadline, 1)
            focused()
            if attempt > 1:
                verify_offer()
                focused()
                remaining(read_deadline, 1)
            bounds = client_bounds(u, hwnd)

            def compose(capture):
                return capture_while_composed(u, hwnd, bounds, read_deadline, lambda: window_pid() == original_pid,
                                              verify_offer, capture)

            image, path, words = read_button(winshot, hwnd, action, out, checkpoint, attempt, read_deadline, bounds, focused, compose)
            focused()
            if client_bounds(u, hwnd) != bounds:
                raise RuntimeError("Game viewport changed after reading the checkpoint keycap")
            match = button_words(words, action)
            word = match[1] if match else None
            confirm = verify_offer
            if word is None and action == "Skip" and verify_covered_skip is not None:
                word = covered_skip_word(image, words)
                confirm = verify_covered_skip
            if word is not None:
                if not matches_keycap(image, word, action):
                    raise RuntimeError(f"{action} Checkpoint keycap does not show the expected keyboard binding in {path.name}")
                try:
                    confirm()
                except ReplaySkipUnavailable:
                    if match is not None:
                        raise
                else:
                    focused()
                    if client_bounds(u, hwnd) != bounds:
                        raise RuntimeError("Game viewport changed before selecting the checkpoint")
                    hold_button(u, action, focused, deadline)
                    return
            if attempt == 6:
                raise RuntimeError(f"{action} Checkpoint label was not identified in {path.name} after {attempt} frames")
            if parked is None:
                # A Windows taskbar thumbnail can cover the leftmost button on a fully drawn fail screen.
                verify_offer()
                focused()
                remaining(read_deadline, 1)
                original_cursor = cursor()
                target = (bounds[0] + image.width // 2, bounds[1] + image.height // 3)
                if original_cursor is None or not u.SetCursorPos(*target):
                    raise RuntimeError("Could not park the pointer away from the checkpoint menu")
                parked = target
            time.sleep(remaining(read_deadline, .4))
    finally:
        if parked is not None and window_pid() == original_pid and u.GetForegroundWindow() == hwnd and cursor() == parked:
            u.SetCursorPos(*original_cursor)
        if previous and previous != hwnd and window_pid() == original_pid and u.GetForegroundWindow() == hwnd and u.IsWindow(previous):
            u.SetForegroundWindow(previous)


def skip_offered_checkpoint(bot, mission, checkpoint, expected, out, record, *, deadline=None, destination_ui=None,
                            expected_party=None, replay_key=None):
    """A joined bots_live.Bot stays connected. record(**fields) logs each native offer and verified destination."""
    joined = bot.wait_for("joined", remaining(deadline, 1))
    if not joined:
        raise RuntimeError("The checkpoint fixture needs its joined guest")
    guest, host = joined["id"], joined["host"]
    party = expected_party

    def check_replay(story):
        replay = story.get("replay") or {}
        if (replay.get("name") != mission or (replay.get("record"), replay.get("requestId")) != replay_key
                or replay.get("state") != "running" or story["running"] not in (None, mission)
                or (story["failScreen"] and story.get("failRecord") != replay_key[0])):
            raise RuntimeError("The original native replay changed during checkpoint setup")

    def same_party(state):
        nonlocal party
        session = state["session"]
        if (host == guest or session["role"] != "host" or session["players"] != 2 or session["hostId"] != host
                or session["myId"] != host or not session["partyHost"] or session["partyMembers"] != [guest]
                or not session["partyId"] or (party is not None and session["partyId"] != party)):
            raise RuntimeError(f"Expected duo host {host}, guest {guest}, party {party}; observed session {session}")
        party = session["partyId"]

    def source_active(offer=None, require_replay_skip=False):
        state = call("GET", "/state", deadline)
        same_party(state)
        current = state["mission"]
        running = current["running"]
        story = None
        if replay_key is not None:
            story = call("GET", "/mission/story", deadline)
            check_replay(story)
        if (expected <= checkpoint or current["checkpoint"] != checkpoint
                or (running != mission and not (offer is not None and running is None))):
            raise RuntimeError(f"Expected {mission} at source checkpoint {checkpoint} before {expected}; "
                               f"observed mission={running!r}, checkpoint={current['checkpoint']}, offer={offer}")
        if offer is not None:
            # The named mission thread ends on the fail screen; short_update owns the sticky-feed message.
            if story is None:
                story = call("GET", "/mission/story", deadline)
            replay = story.get("replay") or {}
            if (not story.get("failScreen") or not offer.get("message") or story.get("failChoices") != offer
                    or story["running"] not in (None, mission) or replay.get("name", mission) != mission):
                raise RuntimeError(f"Native fail offer changed at {mission} checkpoint {checkpoint}: "
                                   f"expected {offer}, observed {story.get('failChoices')}, "
                                   f"running={story['running']!r}, replay={replay.get('name')!r}")
            if require_replay_skip:
                record = replay.get("record")
                if not story.get("replaySkip"):
                    raise ReplaySkipUnavailable("An obscured Skip Checkpoint label requires the same active native replay and skip offer")
                if (not offer.get("skip") or replay.get("name") != mission or replay.get("state") != "running"
                        or not isinstance(record, int) or record <= 0
                        or story["replaySkip"] != dict(mission=mission, record=record, message=offer["message"],
                                                       source=checkpoint, next=expected, party=party, host=host, guest=guest)):
                    raise RuntimeError("An obscured Skip Checkpoint label requires the same active native replay and skip offer")
            return story["running"]
        return current

    source_active()
    last_message = None
    for attempt in range(1, 4):
        source_serial = source_active()["checkpointSerial"]
        bot.send({"cmd": "down"})
        try:
            wait(lambda: any(p["id"] == guest and p.get("downed") for p in call("GET", "/net", deadline)["roster"]),
                 8, "Host did not acknowledge the guest going down", deadline)
            if not call("GET", "/mission/story", deadline)["failScreen"]:
                source_active()
                call("POST", "/mission/fail", deadline)
            failed = wait(lambda: call("GET", "/mission/story", deadline).get("failChoices"), 40,
                          "The native fail screen did not appear", deadline)
            if failed["message"] == last_message:
                raise RuntimeError(f"Repeated fail message {last_message} at failure {attempt}, checkpoint {checkpoint}")
            last_message = failed["message"]
            running = source_active(failed)
            record(mission=mission, sourceCheckpoint=checkpoint, failure=attempt, offered=failed, runningOnOffer=running)
            skipping = failed["skip"]
            if skipping:
                if failed["nextCheckpoint"] != expected:
                    raise RuntimeError(f"The offered destination {failed['nextCheckpoint']} differs from the requested checkpoint {expected}")
                press_button("Skip", out, checkpoint, lambda: source_active(failed), deadline,
                             verify_covered_skip=lambda: source_active(failed, require_replay_skip=True))
            elif running is None:
                press_button("Retry", out, checkpoint, lambda: source_active(failed), deadline)
            else:
                try:
                    call("POST", "/mission/retry-checkpoint", deadline)
                except RuntimeError as exc:
                    if "no active host story checkpoint" not in str(exc) or source_active(failed) is not None:
                        raise
                    press_button("Retry", out, checkpoint, lambda: source_active(failed), deadline)
        finally:
            bot.send({"cmd": "up"})

        last_state = {}
        destination = expected if skipping else checkpoint

        def restored():
            state = call("GET", "/state", deadline)
            same_party(state)
            m, p, screen = state["mission"], state["player"], state["screen"]
            story = None
            if replay_key is not None:
                story = call("GET", "/mission/story", deadline)
                check_replay(story)
                if m["running"] not in (None, mission):
                    raise RuntimeError("Another mission took the replay's place during checkpoint restoration")
            last_state.update(running=m["running"], checkpoint=m["checkpoint"], serial=m["checkpointSerial"],
                              control=p and p["control"], loading=screen["loading"], faded=screen["fadedOut"])
            if (m["running"] != mission or m["checkpoint"] != destination or not (skipping or m["checkpointSerial"] != source_serial)
                    or not p or p["dead"] or p["down"] or screen["loading"] or screen["fadedOut"]):
                return False
            if not p["control"] and (not skipping or destination_ui is None):
                return False
            if story is None:
                story = call("GET", "/mission/story", deadline)
            if story["failScreen"] or (replay_key is not None and story["running"] != mission):
                return False
            if p["control"]:
                return True
            return story.get("running") == mission and destination_ui(state, story)

        try:
            wait(restored, 110, "Native action did not restore playable Story", deadline)
        except RuntimeError as exc:
            raise RuntimeError(f"{exc}; expected {mission} checkpoint {destination}, "
                               f"source serial {source_serial}, observed {last_state}") from exc
        if not skipping:
            record(mission=mission, retriedCheckpoint=checkpoint, sourceSerial=source_serial, restoredSerial=last_state["serial"])
        if skipping:
            record(mission=mission, skippedCheckpoint=checkpoint, restoredCheckpoint=expected,
                   restoredVia="player control" if last_state["control"] else "destination UI")
            return
    raise RuntimeError("The game did not offer Skip Checkpoint after three failures")
