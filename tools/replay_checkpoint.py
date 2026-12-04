"""Select an offered Story checkpoint skip using the game's visible PC fail-screen button."""
import ctypes
from ctypes import wintypes
import json
from pathlib import Path
import subprocess
import time

import rdr2_mcp as bridge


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


def press_button(action, out, checkpoint, verify_offer, deadline):
    import winshot
    hwnd = winshot.find("Red Dead Redemption 2")
    image = winshot.capture(hwnd)
    if winshot.last_method != "dxgi":
        raise RuntimeError("A current DXGI game frame is required to locate Skip Checkpoint; install dxcam for winshot")
    path = out / f"checkpoint-{checkpoint}-{action.lower()}.png"
    image.save(path)
    helper = Path(__file__).with_name("read_game_text.ps1")
    try:
        rows = subprocess.check_output(["powershell", "-NoProfile", "-File", str(helper), "-ImagePath", str(path.resolve())],
                                       text=True, creationflags=subprocess.CREATE_NO_WINDOW, timeout=remaining(deadline, 12))
    except subprocess.SubprocessError as exc:
        raise RuntimeError(f"Could not read the native skip button on {path.name}: {exc}") from exc
    match = button_words(json.loads(rows), action)
    if match is None:
        raise RuntimeError(f"{action} Checkpoint label was not identified in {path.name}")
    left, right = match
    x = int((left["x"] + right["x"] + right["width"]) / 2)
    y = int(left["y"] + left["height"] / 2)
    u = winshot.user32
    previous = u.GetForegroundWindow()
    mouse = wintypes.POINT()
    u.GetCursorPos(ctypes.byref(mouse))
    try:
        winshot.raise_window(hwnd)
        time.sleep(.25)
        rect = wintypes.RECT()
        u.GetWindowRect(hwnd, ctypes.byref(rect))
        if (image.width, image.height) != (rect.right - rect.left, rect.bottom - rect.top):
            raise RuntimeError("Game viewport changed after reading the button")
        u.SetCursorPos(rect.left + x, rect.top + y)
        time.sleep(.25)
        verify_offer()
        if u.GetForegroundWindow() != hwnd:
            raise RuntimeError(f"Game focus changed before pressing {action} Checkpoint")
        if remaining(deadline, 2) < 1.3:
            raise RuntimeError("Insufficient time to press the offered checkpoint button")
        u.mouse_event(2, 0, 0, 0, 0)
        try:
            time.sleep(1.3)
        finally:
            u.mouse_event(4, 0, 0, 0, 0)
    finally:
        u.SetCursorPos(mouse.x, mouse.y)
        if previous and previous != hwnd:
            winshot.raise_window(previous)


def skip_offered_checkpoint(bot, mission, checkpoint, expected, out, record, *, deadline=None, destination_ui=None):
    """A joined bots_live.Bot stays connected. record(**fields) logs each native offer and verified destination."""
    joined = bot.wait_for("joined", remaining(deadline, 1))
    if not joined:
        raise RuntimeError("The checkpoint fixture needs its joined guest")
    guest, host = joined["id"], joined["host"]
    party = None

    def same_party(state):
        nonlocal party
        session = state["session"]
        if (host == guest or session["role"] != "host" or session["players"] != 2 or session["hostId"] != host
                or session["myId"] != host or not session["partyHost"] or session["partyMembers"] != [guest]
                or not session["partyId"] or (party is not None and session["partyId"] != party)):
            raise RuntimeError(f"Expected duo host {host}, guest {guest}, party {party}; observed session {session}")
        party = session["partyId"]

    def source_active(offer=None):
        state = call("GET", "/state", deadline)
        same_party(state)
        current = state["mission"]
        running = current["running"]
        if (expected <= checkpoint or current["checkpoint"] != checkpoint
                or (running != mission and not (offer is not None and running is None))):
            raise RuntimeError(f"Expected {mission} at source checkpoint {checkpoint} before {expected}; "
                               f"observed mission={running!r}, checkpoint={current['checkpoint']}, offer={offer}")
        if offer is not None:
            # The named mission thread ends on the fail screen; short_update owns the sticky-feed message.
            story = call("GET", "/mission/story", deadline)
            replay = story.get("replay") or {}
            if (not story.get("failScreen") or not offer.get("message") or story.get("failChoices") != offer
                    or story["running"] not in (None, mission) or replay.get("name", mission) != mission):
                raise RuntimeError(f"Native fail offer changed at {mission} checkpoint {checkpoint}: "
                                   f"expected {offer}, observed {story.get('failChoices')}, "
                                   f"running={story['running']!r}, replay={replay.get('name')!r}")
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
                press_button("Skip", out, checkpoint, lambda: source_active(failed), deadline)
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
            last_state.update(running=m["running"], checkpoint=m["checkpoint"], serial=m["checkpointSerial"],
                              control=p and p["control"], loading=screen["loading"], faded=screen["fadedOut"])
            if (m["running"] != mission or m["checkpoint"] != destination or not (skipping or m["checkpointSerial"] != source_serial)
                    or not p or p["dead"] or p["down"] or screen["loading"] or screen["fadedOut"]):
                return False
            if not p["control"] and (not skipping or destination_ui is None):
                return False
            story = call("GET", "/mission/story", deadline)
            if story["failScreen"]:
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
